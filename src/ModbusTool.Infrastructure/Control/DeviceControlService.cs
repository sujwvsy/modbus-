using ModbusTool.Domain.Control;
using ModbusTool.Domain.Devices;
using ModbusTool.Domain.Protocol;
using ModbusTool.Infrastructure.Modbus;
using ModbusTool.Infrastructure.Communication;

namespace ModbusTool.Infrastructure.Control;

public sealed class DeviceControlService
{
    private const int MaxCommandSendAttempts = 3;
    private const int MaxStateConfirmAttempts = 3;
    private readonly IModbusDeviceClient _client;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _stateConfirmInterval;
    private readonly Func<TimeSpan, CancellationToken, Task> _confirmationDelayAsync;
    private readonly DeviceCommunicationCoordinator _coordinator;

    public DeviceControlService(
        IModbusDeviceClient client,
        TimeProvider timeProvider,
        TimeSpan? stateConfirmInterval = null,
        Func<TimeSpan, CancellationToken, Task>? confirmationDelayAsync = null,
        DeviceCommunicationCoordinator? coordinator = null)
    {
        _client = client;
        _timeProvider = timeProvider;
        _stateConfirmInterval = stateConfirmInterval ?? TimeSpan.FromMilliseconds(300);
        _confirmationDelayAsync = confirmationDelayAsync ?? Task.Delay;
        _coordinator = coordinator ?? new DeviceCommunicationCoordinator();
    }

    public async Task<IReadOnlyList<DeviceSnapshot>> CloseAllAsync(
        IReadOnlyList<DeviceSnapshot> devices,
        int port,
        CancellationToken cancellationToken,
        Func<DeviceSnapshot, CancellationToken, Task>? onDeviceCompletedAsync = null)
    {
        var closeTasks = devices.Select(async device =>
        {
            var completed = await CloseOneAsync(device, port, cancellationToken);
            if (onDeviceCompletedAsync is not null)
            {
                await onDeviceCompletedAsync(completed, cancellationToken);
            }

            return completed;
        });

        return await Task.WhenAll(closeTasks);
    }

    public async Task<IReadOnlyList<DeviceSnapshot>> OpenAllAsync(
        IReadOnlyList<DeviceSnapshot> devices,
        int port,
        CancellationToken cancellationToken,
        Func<DeviceSnapshot, CancellationToken, Task>? onDeviceCompletedAsync = null)
    {
        var firstAttemptTasks = devices.Select(device => OpenOneAsync(device, port, 1, cancellationToken)).ToArray();
        var result = await Task.WhenAll(firstAttemptTasks);

        for (var index = 0; index < result.Length; index++)
        {
            if (IsCommandSendFailure(result[index]))
            {
                result[index] = await OpenOneAsync(devices[index], port, MaxCommandSendAttempts - 1, cancellationToken);
            }

            if (onDeviceCompletedAsync is not null)
            {
                await onDeviceCompletedAsync(result[index], cancellationToken);
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<DeviceSnapshot>> ResetAllAsync(
        IReadOnlyList<DeviceSnapshot> devices,
        int port,
        CancellationToken cancellationToken)
    {
        var tasks = devices.Select(device => ResetOneAsync(device, port, cancellationToken));
        return await Task.WhenAll(tasks);
    }

    public async Task<IReadOnlyList<DeviceSnapshot>> ReadBreakerStatesAsync(
        IReadOnlyList<DeviceSnapshot> devices,
        int port,
        CancellationToken cancellationToken)
    {
        var tasks = devices.Select(device => ReadBreakerStateAsync(device, port, cancellationToken));
        return await Task.WhenAll(tasks);
    }

    private async Task<DeviceSnapshot> CloseOneAsync(DeviceSnapshot device, int port, CancellationToken cancellationToken)
    {
        await using var lease = await _coordinator.AcquireControlAsync(device.IpAddress, cancellationToken);
        if (device.OnlineState != DeviceOnlineState.Online)
        {
            if (device.OnlineState == DeviceOnlineState.CommunicationError)
            {
                return WithProtection(device, "设备通信异常，禁止合闸");
            }

            return WithProtection(device, "\u8bbe\u5907\u79bb\u7ebf\uff0c\u7981\u6b62\u5408\u95f8");
        }

        DeviceSnapshot checkedDevice;
        try
        {
            var stateRaw = await _client.ReadHoldingRegisterAsync(device.IpAddress, port, IpdsM1Registers.BreakerStateRegister, cancellationToken);
            checkedDevice = device with
            {
                State = IpdsM1ValueConverter.ToDeviceState(stateRaw),
                OnlineState = DeviceOnlineState.Online,
                UpdatedAt = _timeProvider.GetUtcNow(),
                ControlProtectionMessage = null,
                IsTripAlarm = IpdsM1ValueConverter.HasTripAlarm(stateRaw)
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return WithProtection(
                device with
                {
                    OnlineState = DeviceOnlineState.CommunicationError,
                    UpdatedAt = _timeProvider.GetUtcNow()
                },
                $"40906\u8bfb\u53d6\u5931\u8d25\uff0c\u7981\u6b62\u5408\u95f8\uff1a{ex.Message}");
        }

        if (checkedDevice.State == DeviceState.Closed)
        {
            return WithProtection(checkedDevice, "\u8bbe\u5907\u5df2\u5408\u95f8\uff0c\u7981\u6b62\u91cd\u590d\u5408\u95f8");
        }

        if (checkedDevice.State == DeviceState.Unknown)
        {
            return WithProtection(checkedDevice, "\u5206\u5408\u95f8\u72b6\u6001\u672a\u77e5\uff0c\u7981\u6b62\u5408\u95f8");
        }

        var writeResult = await TryWriteCommandAsync(
            device,
            port,
            IpdsM1Registers.CloseRegister,
            IpdsM1Registers.CloseCommandValue,
            MaxCommandSendAttempts,
            "\u5408\u95f8",
            cancellationToken);

        if (!writeResult.Succeeded)
        {
            return WithProtection(checkedDevice, writeResult.Message);
        }

        return await QueryStateAsync(checkedDevice, port, DeviceState.Closed, cancellationToken);
    }

    private async Task<DeviceSnapshot> OpenOneAsync(DeviceSnapshot device, int port, int maxAttempts, CancellationToken cancellationToken)
    {
        await using var lease = await _coordinator.AcquireControlAsync(device.IpAddress, cancellationToken);
        var decision = ControlGuard.CanOpen(device);
        if (!decision.Allowed)
        {
            return device;
        }

        var writeResult = await TryWriteCommandAsync(
            device,
            port,
            IpdsM1Registers.OpenRegister,
            IpdsM1Registers.OpenCommandValue,
            maxAttempts,
            "\u5206\u95f8",
            cancellationToken);

        if (!writeResult.Succeeded)
        {
            return WithProtection(device, writeResult.Message);
        }

        return await QueryStateAsync(device, port, DeviceState.Open, cancellationToken);
    }

    private async Task<DeviceSnapshot> ResetOneAsync(DeviceSnapshot device, int port, CancellationToken cancellationToken)
    {
        await using var lease = await _coordinator.AcquireControlAsync(device.IpAddress, cancellationToken);
        var writeResult = await TryWriteCommandAsync(
            device,
            port,
            IpdsM1Registers.OpenRegister,
            IpdsM1Registers.OpenCommandValue,
            MaxCommandSendAttempts,
            "\u590d\u4f4d\u5206\u95f8",
            cancellationToken);

        if (!writeResult.Succeeded)
        {
            return WithProtection(device, writeResult.Message);
        }

        return await QueryStateAsync(device, port, DeviceState.Open, cancellationToken);
    }

    private async Task<DeviceSnapshot> ReadBreakerStateAsync(DeviceSnapshot device, int port, CancellationToken cancellationToken)
    {
        await using var lease = await _coordinator.AcquireControlAsync(device.IpAddress, cancellationToken);
        try
        {
            var stateRaw = await _client.ReadHoldingRegisterAsync(device.IpAddress, port, IpdsM1Registers.BreakerStateRegister, cancellationToken);
            return device with
            {
                State = IpdsM1ValueConverter.ToDeviceState(stateRaw),
                OnlineState = DeviceOnlineState.Online,
                UpdatedAt = _timeProvider.GetUtcNow(),
                LastControlResultCode = null,
                ControlResultReadError = null,
                ControlProtectionMessage = null,
                IsTripAlarm = IpdsM1ValueConverter.HasTripAlarm(stateRaw)
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return device with
            {
                State = DeviceState.Unknown,
                OnlineState = DeviceOnlineState.CommunicationError,
                UpdatedAt = _timeProvider.GetUtcNow(),
                ControlResultReadError = $"40906\u8bfb\u53d6\u5931\u8d25\uff1a{ex.Message}",
                ControlProtectionMessage = null
            };
        }
    }

    private async Task<DeviceSnapshot> QueryStateAsync(DeviceSnapshot device, int port, DeviceState expectedState, CancellationToken cancellationToken)
    {
        StateReadResult stateResult;
        try
        {
            stateResult = await ReadConfirmedStateAsync(device.IpAddress, port, expectedState, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return WithProtection(
                device with
                {
                    State = DeviceState.Unknown,
                    OnlineState = DeviceOnlineState.CommunicationError,
                    UpdatedAt = _timeProvider.GetUtcNow()
                },
                $"命令后40906读取失败，无法确认分合闸状态：{ex.Message}");
        }

        ushort? controlResultCode = null;
        string? controlResultReadError = null;

        try
        {
            controlResultCode = await _client.ReadHoldingRegisterAsync(device.IpAddress, port, IpdsM1Registers.ControlResultRegister, cancellationToken);
        }
        catch (Exception ex)
        {
            controlResultReadError = $"40907\u8bfb\u53d6\u5931\u8d25\uff1a{ex.Message}";
        }

        return device with
        {
            State = IpdsM1ValueConverter.ToDeviceState(stateResult.Raw),
            OnlineState = DeviceOnlineState.Online,
            UpdatedAt = _timeProvider.GetUtcNow(),
            LastControlResultCode = controlResultCode,
            ControlResultReadError = controlResultReadError,
            StateConfirmationAttempt = stateResult.Attempt,
            ControlProtectionMessage = stateResult.Confirmed ? null : "\u547d\u4ee4\u5df2\u53d1\u51fa\uff0c\u4f46\u5206\u5408\u95f8\u72b6\u6001\u672a\u786e\u8ba4",
            IsTripAlarm = IpdsM1ValueConverter.HasTripAlarm(stateResult.Raw)
        };
    }

    private async Task<StateReadResult> ReadConfirmedStateAsync(string ipAddress, int port, DeviceState expectedState, CancellationToken cancellationToken)
    {
        await _confirmationDelayAsync(TimeSpan.FromMilliseconds(100), cancellationToken);

        ushort stateRaw = 0;
        for (var attempt = 1; attempt <= MaxStateConfirmAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stateRaw = await _client.ReadHoldingRegisterAsync(ipAddress, port, IpdsM1Registers.BreakerStateRegister, cancellationToken);
            if (IpdsM1ValueConverter.ToDeviceState(stateRaw) == expectedState)
            {
                return new StateReadResult(stateRaw, true, attempt);
            }

            if (attempt == MaxStateConfirmAttempts)
            {
                return new StateReadResult(stateRaw, false, attempt);
            }

            if (_stateConfirmInterval > TimeSpan.Zero)
            {
                await Task.Delay(_stateConfirmInterval, cancellationToken);
            }
        }

        return new StateReadResult(stateRaw, false, MaxStateConfirmAttempts);
    }

    private async Task<CommandWriteResult> TryWriteCommandAsync(
        DeviceSnapshot device,
        int port,
        ushort register,
        ushort value,
        int maxAttempts,
        string actionName,
        CancellationToken cancellationToken)
    {
        Exception? lastException = null;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _client.WriteSingleRegisterAsync(device.IpAddress, port, register, value, cancellationToken);
                return CommandWriteResult.Success;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastException = ex;
            }
        }

        return CommandWriteResult.Failure($"{actionName}\u6307\u4ee4\u53d1\u9001\u5931\u8d25\uff0c\u5df2\u91cd\u8bd5{maxAttempts}\u6b21\uff1a{lastException?.Message}");
    }

    private static bool IsCommandSendFailure(DeviceSnapshot snapshot)
    {
        return snapshot.ControlProtectionMessage?.Contains("\u6307\u4ee4\u53d1\u9001\u5931\u8d25") == true;
    }

    private DeviceSnapshot WithProtection(DeviceSnapshot device, string message)
    {
        return device with
        {
            UpdatedAt = _timeProvider.GetUtcNow(),
            ControlProtectionMessage = message,
            LastControlResultCode = null,
            ControlResultReadError = null
        };
    }

    private sealed record CommandWriteResult(bool Succeeded, string Message)
    {
        public static CommandWriteResult Success { get; } = new(true, "");

        public static CommandWriteResult Failure(string message)
        {
            return new CommandWriteResult(false, message);
        }
    }

    private sealed record StateReadResult(ushort Raw, bool Confirmed, int Attempt);
}
