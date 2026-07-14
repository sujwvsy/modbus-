using ModbusTool.Domain.Devices;
using ModbusTool.Domain.Protocol;
using ModbusTool.Infrastructure.Modbus;
using ModbusTool.Infrastructure.Communication;
using System.Net.Sockets;

namespace ModbusTool.Infrastructure.Polling;

public sealed class DevicePoller
{
    private readonly IModbusDeviceClient _client;
    private readonly TimeProvider _timeProvider;
    private readonly DeviceCommunicationCoordinator _coordinator;

    public DevicePoller(IModbusDeviceClient client, TimeProvider timeProvider, DeviceCommunicationCoordinator? coordinator = null)
    {
        _client = client;
        _timeProvider = timeProvider;
        _coordinator = coordinator ?? new DeviceCommunicationCoordinator();
    }

    public async Task<IReadOnlyList<DeviceSnapshot>> PollOnceAsync(
        IReadOnlyList<string> ipAddresses,
        int port,
        CancellationToken cancellationToken)
    {
        var result = new List<DeviceSnapshot>(ipAddresses.Count);

        for (var index = 0; index < ipAddresses.Count; index++)
        {
            var ipAddress = ipAddresses[index];
            if (!_coordinator.TryAcquirePolling(ipAddress, out var lease))
            {
                result.Add(new DeviceSnapshot(
                    index + 1,
                    ipAddress,
                    null,
                    null,
                    DeviceState.Unknown,
                    DeviceOnlineState.Offline,
                    _timeProvider.GetUtcNow(),
                    IsPollingSkipped: true));
                continue;
            }

            await using (lease!)
            {
            try
            {
                var readResult = await _client.ReadMeasurementsAndStateAsync(ipAddress, port, cancellationToken);

                result.Add(new DeviceSnapshot(
                    DeviceId: index + 1,
                    IpAddress: ipAddress,
                    Voltage: IpdsM1ValueConverter.ToVoltageVolts(readResult.VoltageRaw),
                    Current: IpdsM1ValueConverter.ToCurrentAmps(readResult.CurrentRaw),
                    State: IpdsM1ValueConverter.ToDeviceState(readResult.BreakerStateRaw),
                    OnlineState: DeviceOnlineState.Online,
                    UpdatedAt: _timeProvider.GetUtcNow(),
                    IsTripAlarm: IpdsM1ValueConverter.HasTripAlarm(readResult.BreakerStateRaw)));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Add(new DeviceSnapshot(
                    DeviceId: index + 1,
                    IpAddress: ipAddress,
                    Voltage: null,
                    Current: null,
                    State: DeviceState.Unknown,
                    OnlineState: DeviceOnlineState.CommunicationError,
                    UpdatedAt: _timeProvider.GetUtcNow(),
                    PollFailureKind: ClassifyFailure(ex),
                    CommunicationError: ex.Message));
            }
            }
        }

        return result;
    }

    private static PollFailureKind ClassifyFailure(Exception exception)
    {
        return exception switch
        {
            TimeoutException => PollFailureKind.Network,
            SocketException => PollFailureKind.Network,
            IOException => PollFailureKind.Network,
            _ => PollFailureKind.ProtocolOrData
        };
    }
}
