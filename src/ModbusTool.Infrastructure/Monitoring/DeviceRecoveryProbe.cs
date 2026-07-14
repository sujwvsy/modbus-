using ModbusTool.Domain.Devices;
using ModbusTool.Domain.Protocol;
using ModbusTool.Infrastructure.Communication;
using ModbusTool.Infrastructure.Modbus;

namespace ModbusTool.Infrastructure.Monitoring;

public sealed class DeviceRecoveryProbe
{
    private readonly IModbusDeviceClient _client;
    private readonly DeviceCommunicationCoordinator _coordinator;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _interval;

    public DeviceRecoveryProbe(IModbusDeviceClient client, DeviceCommunicationCoordinator coordinator, TimeProvider timeProvider, TimeSpan? interval = null)
    {
        _client = client;
        _coordinator = coordinator;
        _timeProvider = timeProvider;
        _interval = interval ?? TimeSpan.FromMilliseconds(100);
    }

    public async Task ProbeUntilRecoveredAsync(int deviceId, string ipAddress, int port, Func<DeviceSnapshot, Task> recovered, CancellationToken cancellationToken)
    {
        var attemptCount = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (_coordinator.TryAcquireRecovery(ipAddress, out var lease))
            {
                await using (lease!)
                {
                    try
                    {
                        attemptCount++;
                        var raw = await _client.ReadHoldingRegisterAsync(ipAddress, port, IpdsM1Registers.BreakerStateRegister, cancellationToken);
                        var controlResult = await _client.ReadHoldingRegisterAsync(ipAddress, port, IpdsM1Registers.ControlResultRegister, cancellationToken);
                        await recovered(new DeviceSnapshot(
                            deviceId,
                            ipAddress,
                            null,
                            null,
                            IpdsM1ValueConverter.ToDeviceState(raw),
                            DeviceOnlineState.Online,
                            _timeProvider.GetUtcNow(),
                            LastControlResultCode: controlResult,
                            IsTripAlarm: IpdsM1ValueConverter.HasTripAlarm(raw),
                            RecoveryProbeAttemptCount: attemptCount));
                        return;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch
                    {
                    }
                }
            }

            await Task.Delay(_interval, cancellationToken);
        }
    }
}
