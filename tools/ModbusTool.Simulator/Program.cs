using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ModbusTool.Domain.Devices;
using ModbusTool.Infrastructure.Communication;
using ModbusTool.Infrastructure.Control;
using ModbusTool.Infrastructure.Automation;
using ModbusTool.Infrastructure.Modbus;
using ModbusTool.Infrastructure.Polling;

const int Port = 1502;
var runAutomationStress = args.Contains("--automation-stress", StringComparer.OrdinalIgnoreCase);
var runStress = args.Contains("--stress", StringComparer.OrdinalIgnoreCase) || runAutomationStress;
var durationSeconds = GetIntArgument(args, "--seconds", runStress ? 1800 : 0);
var faultRate = GetIntArgument(args, "--fault-rate", runStress ? 15 : 0, allowZero: true);
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

await using var server = new ModbusSimulator(Port, new FaultProfile(faultRate));
server.Start(cancellation.Token);
Console.WriteLine($"Modbus simulator listening on 127.0.0.1-127.0.0.254:{Port}, faultRate={faultRate}%.");

if (!runStress)
{
    Console.WriteLine("Press Ctrl+C to stop.");
    await Task.Delay(Timeout.InfiniteTimeSpan, cancellation.Token);
    return;
}

await Task.Delay(200, cancellation.Token);
var stress = runAutomationStress
    ? await RunAutomationStressAsync(durationSeconds, cancellation.Token)
    : await RunStressAsync(durationSeconds, cancellation.Token);
Console.WriteLine($"Stress result: mode={(runAutomationStress ? "automation" : "control")}, rounds={stress.Rounds}, completedCycles={stress.CompletedCycles}, elapsedMs={stress.Elapsed.TotalMilliseconds:F0}, {stress.Metrics}, requests={server.RequestCount}, maxConnections={server.MaxConcurrentConnections}, faults={server.FaultSummary}.");

static async Task<StressResult> RunStressAsync(int durationSeconds, CancellationToken cancellationToken)
{
    var ips = Enumerable.Range(1, 254).Select(index => $"127.0.0.{index}").ToArray();
    var coordinator = new DeviceCommunicationCoordinator();
    var client = new ModbusTcpDeviceClient(TimeSpan.FromSeconds(2));
    var poller = new DevicePoller(client, TimeProvider.System, coordinator);
    var control = new DeviceControlService(client, TimeProvider.System, coordinator: coordinator);
    var devices = ips.Select((ip, index) => new DeviceSnapshot(index + 1, ip, null, null, DeviceState.Open, DeviceOnlineState.Online, DateTimeOffset.UtcNow)).ToArray();
    var stopAt = DateTimeOffset.UtcNow.AddSeconds(durationSeconds);
    var rounds = 0;
    var metrics = new StressMetrics();
    var startedAt = Stopwatch.GetTimestamp();

    while (DateTimeOffset.UtcNow < stopAt)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Console.WriteLine($"round {rounds + 1}: starting");
        var roundStartedAt = Stopwatch.GetTimestamp();
        var pollTask = poller.PollOnceAsync(ips, Port, cancellationToken);
        var openTask = control.OpenAllAsync(devices, Port, cancellationToken);
        await Task.WhenAll(pollTask, openTask);

        var polled = await pollTask;
        var opened = await openTask;
        metrics.RecordPoll(polled);
        metrics.RecordControl(devices, opened, DeviceState.Open);

        var closed = await control.CloseAllAsync(opened, Port, cancellationToken);
        metrics.RecordControl(opened, closed, DeviceState.Closed);

        var recovery = await poller.PollOnceAsync(ips, Port, cancellationToken);
        metrics.RecordPoll(recovery);
        devices = MergeRecoverySnapshots(closed, recovery);
        rounds++;
        Console.WriteLine($"round {rounds}: elapsedMs={Stopwatch.GetElapsedTime(roundStartedAt).TotalMilliseconds:F0}, {metrics}");
    }

    return new StressResult(rounds, 0, metrics, Stopwatch.GetElapsedTime(startedAt));
}

static async Task<StressResult> RunAutomationStressAsync(int durationSeconds, CancellationToken cancellationToken)
{
    var ips = Enumerable.Range(1, 254).Select(index => $"127.0.0.{index}").ToArray();
    var coordinator = new DeviceCommunicationCoordinator();
    var client = new ModbusTcpDeviceClient(TimeSpan.FromSeconds(2));
    var poller = new DevicePoller(client, TimeProvider.System, coordinator);
    var control = new DeviceControlService(client, TimeProvider.System, coordinator: coordinator);
    var automation = new AutomationService(control);
    var devices = ips.Select((ip, index) => new DeviceSnapshot(index + 1, ip, null, null, DeviceState.Open, DeviceOnlineState.Online, DateTimeOffset.UtcNow)).ToArray();
    var stopAt = DateTimeOffset.UtcNow.AddSeconds(durationSeconds);
    var metrics = new StressMetrics();
    var startedAt = Stopwatch.GetTimestamp();
    var rounds = 0;

    while (DateTimeOffset.UtcNow < stopAt)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Console.WriteLine($"automation round {rounds + 1}: starting");
        var roundStartedAt = Stopwatch.GetTimestamp();
        var pollTask = poller.PollOnceAsync(ips, Port, cancellationToken);
        var automationTask = automation.RunOneCycleAsync(devices, Port, TimeSpan.Zero, cancellationToken);
        await Task.WhenAll(pollTask, automationTask);

        var polled = await pollTask;
        var cycle = await automationTask;
        metrics.RecordPoll(polled);
        metrics.RecordControl(devices, cycle.AfterClose, DeviceState.Closed);
        metrics.RecordControl(cycle.AfterClose, cycle.AfterOpen, DeviceState.Open);

        var recovery = await poller.PollOnceAsync(ips, Port, cancellationToken);
        metrics.RecordPoll(recovery);
        devices = MergeRecoverySnapshots(cycle.AfterOpen, recovery);
        rounds++;
        Console.WriteLine($"automation round {rounds}: elapsedMs={Stopwatch.GetElapsedTime(roundStartedAt).TotalMilliseconds:F0}, completedCycles={automation.CompletedOpenCloseCount}, {metrics}");
    }

    return new StressResult(rounds, automation.CompletedOpenCloseCount, metrics, Stopwatch.GetElapsedTime(startedAt));
}

static DeviceSnapshot[] MergeRecoverySnapshots(IReadOnlyList<DeviceSnapshot> controlResults, IReadOnlyList<DeviceSnapshot> recoverySnapshots)
{
    return controlResults.Zip(recoverySnapshots).Select(pair =>
    {
        var (controlResult, recovery) = pair;
        return recovery.OnlineState == DeviceOnlineState.Online
            ? controlResult with
            {
                State = recovery.State,
                OnlineState = DeviceOnlineState.Online,
                UpdatedAt = recovery.UpdatedAt,
                IsTripAlarm = recovery.IsTripAlarm,
                ControlProtectionMessage = null,
                ControlResultReadError = null
            }
            : controlResult;
    }).ToArray();
}

static int GetIntArgument(string[] args, string name, int fallback, bool allowZero = false)
{
    var index = Array.FindIndex(args, value => value.Equals(name, StringComparison.OrdinalIgnoreCase));
    return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out var value) && (value > 0 || allowZero && value == 0) ? value : fallback;
}

internal sealed class StressMetrics
{
    public int PollSuccesses { get; private set; }
    public int PollFailures { get; private set; }
    public int PollLeaseSkips { get; private set; }
    public int ControlSuccesses { get; private set; }
    public int ControlProtectionSkips { get; private set; }
    public int ControlCommandSendFailures { get; private set; }
    public int ControlConfirmationFailures { get; private set; }

    public void RecordPoll(IReadOnlyList<DeviceSnapshot> snapshots)
    {
        foreach (var snapshot in snapshots)
        {
            if (snapshot.IsPollingSkipped) PollLeaseSkips++;
            else if (snapshot.OnlineState == DeviceOnlineState.Online) PollSuccesses++;
            else PollFailures++;
        }
    }

    public void RecordControl(IReadOnlyList<DeviceSnapshot> inputs, IReadOnlyList<DeviceSnapshot> results, DeviceState expectedState)
    {
        foreach (var pair in inputs.Zip(results))
        {
            if (pair.First.OnlineState != DeviceOnlineState.Online) ControlProtectionSkips++;
            else if (pair.Second.State == expectedState && pair.Second.ControlProtectionMessage is null) ControlSuccesses++;
            else if (pair.Second.ControlProtectionMessage?.Contains("指令发送失败", StringComparison.Ordinal) == true) ControlCommandSendFailures++;
            else ControlConfirmationFailures++;
        }
    }

    public override string ToString() => $"pollSuccesses={PollSuccesses}, pollFailures={PollFailures}, pollLeaseSkips={PollLeaseSkips}, controlSuccesses={ControlSuccesses}, controlProtectionSkips={ControlProtectionSkips}, controlCommandSendFailures={ControlCommandSendFailures}, controlConfirmationFailures={ControlConfirmationFailures}";
}

internal sealed record StressResult(int Rounds, int CompletedCycles, StressMetrics Metrics, TimeSpan Elapsed);

internal enum FaultKind
{
    None,
    DropConnection,
    ConnectionReset,
    NetworkBlackout,
    DelayedResponse,
    PartialResponse,
    FragmentedResponse,
    ModbusException,
    InvalidTransactionId,
    InvalidFunction,
    InvalidByteCount,
    IgnoreWrite,
    DeviceRestart,
    TripAlarm
}

internal sealed record FaultDecision(FaultKind Kind, bool IsInjected, bool IsBlackoutAffected);

internal sealed class FaultProfile
{
    private readonly int _faultRate;
    private readonly Func<int, int> _nextRandom;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _blackoutUntil = new(StringComparer.Ordinal);

    public FaultProfile(int faultRate)
        : this(faultRate, Random.Shared.Next)
    {
    }

    public FaultProfile(int faultRate, Func<int, int> nextRandom)
    {
        _faultRate = Math.Clamp(faultRate, 0, 90);
        _nextRandom = nextRandom;
    }

    public FaultDecision Next(byte function, string deviceIp)
    {
        if (_blackoutUntil.TryGetValue(deviceIp, out var until))
        {
            if (until > DateTimeOffset.UtcNow)
            {
                return new FaultDecision(FaultKind.NetworkBlackout, IsInjected: false, IsBlackoutAffected: true);
            }

            _blackoutUntil.TryRemove(deviceIp, out _);
        }

        if (_faultRate == 0 || _nextRandom(100) >= _faultRate)
        {
            return new FaultDecision(FaultKind.None, IsInjected: false, IsBlackoutAffected: false);
        }

        var choices = function == 0x06
            ? new[] { FaultKind.DropConnection, FaultKind.ConnectionReset, FaultKind.NetworkBlackout, FaultKind.DelayedResponse, FaultKind.PartialResponse, FaultKind.FragmentedResponse, FaultKind.ModbusException, FaultKind.InvalidTransactionId, FaultKind.InvalidFunction, FaultKind.IgnoreWrite, FaultKind.DeviceRestart, FaultKind.TripAlarm }
            : new[] { FaultKind.DropConnection, FaultKind.ConnectionReset, FaultKind.NetworkBlackout, FaultKind.DelayedResponse, FaultKind.PartialResponse, FaultKind.FragmentedResponse, FaultKind.ModbusException, FaultKind.InvalidTransactionId, FaultKind.InvalidFunction, FaultKind.InvalidByteCount, FaultKind.DeviceRestart, FaultKind.TripAlarm };
        var selected = choices[_nextRandom(choices.Length)];
        if (selected == FaultKind.NetworkBlackout)
        {
            _blackoutUntil[deviceIp] = DateTimeOffset.UtcNow.AddSeconds(5);
        }

        return new FaultDecision(selected, IsInjected: true, IsBlackoutAffected: false);
    }
}

internal sealed class ModbusSimulator : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly FaultProfile _faults;
    private readonly ConcurrentDictionary<string, SimulatedDevice> _devices = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<FaultKind, int> _injectedFaultCounts = new();
    private int _blackoutAffectedRequests;
    private int _requestCount;
    private int _activeConnections;
    private int _maxConcurrentConnections;

    public ModbusSimulator(int port, FaultProfile faults)
    {
        _listener = new TcpListener(IPAddress.Any, port);
        _faults = faults;
    }

    public int RequestCount => Volatile.Read(ref _requestCount);

    public int MaxConcurrentConnections => Volatile.Read(ref _maxConcurrentConnections);

    public string FaultSummary => $"injected={string.Join(", ", _injectedFaultCounts.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key}={pair.Value}"))}; blackoutAffected={Volatile.Read(ref _blackoutAffectedRequests)}";

    public void Start(CancellationToken cancellationToken)
    {
        _listener.Start();
        _ = AcceptLoopAsync(_listener, cancellationToken);
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(cancellationToken);
                _ = HandleClientAsync(client, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            if (client.Client.RemoteEndPoint is not IPEndPoint remoteEndpoint || !IPAddress.IsLoopback(remoteEndpoint.Address))
            {
                return;
            }

            var active = Interlocked.Increment(ref _activeConnections);
            UpdateMaximum(active);
            try
            {
                var endpoint = (IPEndPoint?)client.Client.LocalEndPoint;
                var deviceIp = endpoint?.Address.ToString() ?? "0.0.0.0";
                var device = _devices.GetOrAdd(deviceIp, _ => new SimulatedDevice());
                await using var stream = client.GetStream();
                while (!cancellationToken.IsCancellationRequested)
                {
                var header = new byte[7];
                await stream.ReadExactlyAsync(header, cancellationToken);
                var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2));
                if (length < 2)
                {
                    return;
                }

                var request = new byte[length - 1];
                await stream.ReadExactlyAsync(request, cancellationToken);
                Interlocked.Increment(ref _requestCount);
                var faultDecision = _faults.Next(request[0], deviceIp);
                var fault = faultDecision.Kind;
                if (faultDecision.IsInjected)
                {
                    _injectedFaultCounts.AddOrUpdate(fault, 1, (_, count) => count + 1);
                }
                else if (faultDecision.IsBlackoutAffected)
                {
                    Interlocked.Increment(ref _blackoutAffectedRequests);
                }

                if (fault is FaultKind.DropConnection or FaultKind.NetworkBlackout)
                {
                    return;
                }

                if (fault == FaultKind.ConnectionReset)
                {
                    client.LingerState = new LingerOption(true, 0);
                    return;
                }

                if (fault == FaultKind.DeviceRestart)
                {
                    device.Restart();
                    return;
                }

                if (fault == FaultKind.TripAlarm)
                {
                    device.TriggerTripAlarm();
                }

                if (fault == FaultKind.DelayedResponse)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
                }

                var responsePdu = fault == FaultKind.ModbusException
                    ? new byte[] { (byte)(request[0] | 0x80), 0x06 }
                    : device.Handle(request, fault == FaultKind.IgnoreWrite);
                if (fault == FaultKind.InvalidFunction)
                {
                    responsePdu[0] = responsePdu[0] == 0x03 ? (byte)0x04 : (byte)0x03;
                }
                else if (fault == FaultKind.InvalidByteCount && responsePdu.Length > 1 && responsePdu[0] == 0x03)
                {
                    responsePdu[1] = 0;
                }

                var responseHeader = header.ToArray();
                if (fault == FaultKind.InvalidTransactionId)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(responseHeader, (ushort)(BinaryPrimitives.ReadUInt16BigEndian(responseHeader) + 1));
                }
                BinaryPrimitives.WriteUInt16BigEndian(responseHeader.AsSpan(4, 2), (ushort)(responsePdu.Length + 1));
                await stream.WriteAsync(responseHeader, cancellationToken);
                if (fault == FaultKind.PartialResponse)
                {
                    await stream.WriteAsync(responsePdu.AsMemory(0, Math.Max(1, responsePdu.Length / 2)), cancellationToken);
                    return;
                }

                if (fault == FaultKind.FragmentedResponse && responsePdu.Length > 1)
                {
                    var split = Math.Max(1, responsePdu.Length / 2);
                    await stream.WriteAsync(responsePdu.AsMemory(0, split), cancellationToken);
                    await Task.Delay(20, cancellationToken);
                    await stream.WriteAsync(responsePdu.AsMemory(split), cancellationToken);
                    return;
                }

                await stream.WriteAsync(responsePdu, cancellationToken);
                }
            }
            catch (IOException)
            {
            }
            finally
            {
                Interlocked.Decrement(ref _activeConnections);
            }
        }
    }

    private void UpdateMaximum(int active)
    {
        while (true)
        {
            var current = Volatile.Read(ref _maxConcurrentConnections);
            if (active <= current || Interlocked.CompareExchange(ref _maxConcurrentConnections, active, current) == current)
            {
                return;
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _listener.Stop();
        return ValueTask.CompletedTask;
    }
}

internal sealed class SimulatedDevice
{
    private const ushort BreakerStateAddress = 905;
    private const ushort ControlResultAddress = 906;
    private const ushort CloseAddress = 900;
    private const ushort OpenAddress = 901;
    private readonly object _gate = new();
    private ushort _breakerState = 2;
    private ushort _controlResult;

    public byte[] Handle(byte[] request, bool ignoreWrite)
    {
        lock (_gate)
        {
            return request[0] switch
            {
                0x03 => ReadHoldingRegisters(request),
                0x06 => WriteSingleRegister(request, ignoreWrite),
                _ => new byte[] { (byte)(request[0] | 0x80), 0x01 }
            };
        }
    }

    public void Restart()
    {
        lock (_gate)
        {
            _breakerState = 2;
            _controlResult = 0;
        }
    }

    public void TriggerTripAlarm()
    {
        lock (_gate)
        {
            _breakerState = (ushort)(_breakerState & 0b0001);
        }
    }

    private byte[] ReadHoldingRegisters(byte[] request)
    {
        if (request.Length != 5)
        {
            return new byte[] { 0x83, 0x03 };
        }

        var address = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(1, 2));
        var count = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(3, 2));
        if (count == 0 || count > 125)
        {
            return new byte[] { 0x83, 0x03 };
        }

        var response = new byte[2 + count * 2];
        response[0] = 0x03;
        response[1] = (byte)(count * 2);
        for (var index = 0; index < count; index++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2 + index * 2, 2), ReadRegister((ushort)(address + index)));
        }

        return response;
    }

    private byte[] WriteSingleRegister(byte[] request, bool ignoreWrite)
    {
        if (request.Length != 5)
        {
            return new byte[] { 0x86, 0x03 };
        }

        var address = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(1, 2));
        var value = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(3, 2));
        if (!ignoreWrite && address == CloseAddress && value == 0x5AA5)
        {
            _breakerState = 3;
            _controlResult = 0;
        }
        else if (!ignoreWrite && address == OpenAddress && value == 0xAA55)
        {
            _breakerState = 2;
            _controlResult = 0;
        }

        return request;
    }

    private ushort ReadRegister(ushort address)
    {
        return address switch
        {
            0 => 1234,
            1 => 22035,
            BreakerStateAddress => _breakerState,
            ControlResultAddress => _controlResult,
            _ => 0
        };
    }
}
