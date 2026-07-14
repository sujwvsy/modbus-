namespace ModbusTool.Infrastructure.Modbus;

public sealed class UnavailableModbusDeviceClient : IModbusDeviceClient
{
    public Task<DeviceMeasurementReadResult> ReadMeasurementsAndStateAsync(string ipAddress, int port, CancellationToken cancellationToken)
    {
        throw new TimeoutException("尚未接入真实 Modbus TCP 客户端。");
    }

    public Task<ushort> ReadHoldingRegisterAsync(string ipAddress, int port, ushort register, CancellationToken cancellationToken)
    {
        throw new TimeoutException("尚未接入真实 Modbus TCP 客户端");
    }

    public Task WriteSingleRegisterAsync(string ipAddress, int port, ushort register, ushort value, CancellationToken cancellationToken)
    {
        throw new TimeoutException("尚未接入真实 Modbus TCP 客户端");
    }
}
