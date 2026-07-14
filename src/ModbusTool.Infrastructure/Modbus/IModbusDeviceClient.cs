namespace ModbusTool.Infrastructure.Modbus;

public interface IModbusDeviceClient
{
    Task<DeviceMeasurementReadResult> ReadMeasurementsAndStateAsync(
        string ipAddress,
        int port,
        CancellationToken cancellationToken);

    Task<ushort> ReadHoldingRegisterAsync(
        string ipAddress,
        int port,
        ushort register,
        CancellationToken cancellationToken);

    Task WriteSingleRegisterAsync(
        string ipAddress,
        int port,
        ushort register,
        ushort value,
        CancellationToken cancellationToken);
}

public sealed record DeviceMeasurementReadResult(
    ushort CurrentRaw,
    ushort VoltageRaw,
    ushort BreakerStateRaw);
