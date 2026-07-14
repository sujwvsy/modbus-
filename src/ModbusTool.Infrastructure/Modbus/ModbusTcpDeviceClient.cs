using System.Buffers.Binary;
using System.Net.Sockets;
using ModbusTool.Domain.Protocol;

namespace ModbusTool.Infrastructure.Modbus;

public sealed class ModbusTcpDeviceClient : IModbusDeviceClient
{
    private const ushort HoldingRegisterBase = 40001;
    private readonly TimeSpan _timeout;
    private readonly byte _unitId;
    private ushort _nextTransactionId;

    public ModbusTcpDeviceClient(TimeSpan? timeout = null, byte unitId = 1)
    {
        _timeout = timeout ?? TimeSpan.FromMilliseconds(800);
        _unitId = unitId;
    }

    public async Task<DeviceMeasurementReadResult> ReadMeasurementsAndStateAsync(
        string ipAddress,
        int port,
        CancellationToken cancellationToken)
    {
        using var tcp = new TcpClient();
        await ConnectAsync(tcp, ipAddress, port, cancellationToken);

        var measurements = await ReadHoldingRegistersAsync(
            tcp,
            ipAddress,
            port,
            IpdsM1Registers.CurrentRegister,
            2,
            cancellationToken);
        var breakerState = await ReadHoldingRegisterAsync(
            tcp,
            ipAddress,
            port,
            IpdsM1Registers.BreakerStateRegister,
            cancellationToken);

        return new DeviceMeasurementReadResult(measurements[0], measurements[1], breakerState);
    }

    public async Task<ushort> ReadHoldingRegisterAsync(
        string ipAddress,
        int port,
        ushort register,
        CancellationToken cancellationToken)
    {
        using var tcp = new TcpClient();
        await ConnectAsync(tcp, ipAddress, port, cancellationToken);
        return await ReadHoldingRegisterAsync(tcp, ipAddress, port, register, cancellationToken);
    }

    public async Task WriteSingleRegisterAsync(
        string ipAddress,
        int port,
        ushort register,
        ushort value,
        CancellationToken cancellationToken)
    {
        var transactionId = NextTransactionId();
        var address = ToProtocolAddress(register);
        var request = new byte[12];
        WriteMbapHeader(request, transactionId, pduLength: 5);
        request[7] = 0x06;
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(8), address);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(10), value);

        using var tcp = new TcpClient();
        await ConnectAsync(tcp, ipAddress, port, cancellationToken);
        var response = await SendRequestAsync(tcp, ipAddress, port, request, 0x06, transactionId, cancellationToken);
        if (response.Length != 12 ||
            BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(8)) != address ||
            BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(10)) != value)
        {
            throw new InvalidDataException($"Modbus 写入响应校验失败，寄存器={register}");
        }
    }

    private async Task<ushort> ReadHoldingRegisterAsync(
        TcpClient tcp,
        string ipAddress,
        int port,
        ushort register,
        CancellationToken cancellationToken)
    {
        var values = await ReadHoldingRegistersAsync(tcp, ipAddress, port, register, 1, cancellationToken);
        return values[0];
    }

    private async Task<ushort[]> ReadHoldingRegistersAsync(
        TcpClient tcp,
        string ipAddress,
        int port,
        ushort register,
        ushort count,
        CancellationToken cancellationToken)
    {
        var transactionId = NextTransactionId();
        var address = ToProtocolAddress(register);
        var request = new byte[12];
        WriteMbapHeader(request, transactionId, pduLength: 5);
        request[7] = 0x03;
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(8), address);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(10), count);

        var response = await SendRequestAsync(tcp, ipAddress, port, request, 0x03, transactionId, cancellationToken);
        var expectedByteCount = count * 2;
        if (response.Length != 9 + expectedByteCount || response[8] != expectedByteCount)
        {
            throw new InvalidDataException($"Modbus 读取响应长度无效，寄存器={register}");
        }

        var values = new ushort[count];
        for (var index = 0; index < count; index++)
        {
            values[index] = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(9 + index * 2));
        }

        return values;
    }

    private async Task ConnectAsync(TcpClient tcp, string ipAddress, int port, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);
        try
        {
            await tcp.ConnectAsync(ipAddress, port, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"连接 Modbus 设备超时：{ipAddress}:{port}");
        }
    }

    private async Task<byte[]> SendRequestAsync(
        TcpClient tcp,
        string ipAddress,
        int port,
        byte[] request,
        byte expectedFunction,
        ushort transactionId,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);
        try
        {
            var stream = tcp.GetStream();
            await stream.WriteAsync(request, timeoutCts.Token);

            var header = new byte[7];
            await stream.ReadExactlyAsync(header, timeoutCts.Token);
            var responseTransactionId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0));
            var protocolId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
            var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
            if (responseTransactionId != transactionId || protocolId != 0 || length < 2)
            {
                throw new InvalidDataException("Modbus TCP 响应头校验失败。");
            }

            var body = new byte[length];
            body[0] = header[6];
            await stream.ReadExactlyAsync(body.AsMemory(1), timeoutCts.Token);

            var function = body[1];
            if ((function & 0x80) != 0)
            {
                var exceptionCode = body.Length > 2 ? body[2] : (byte)0;
                throw new InvalidDataException($"Modbus 异常响应，功能码=0x{function:X2}，异常码=0x{exceptionCode:X2}");
            }

            if (function != expectedFunction)
            {
                throw new InvalidDataException($"Modbus 响应功能码不匹配，期望=0x{expectedFunction:X2}，实际=0x{function:X2}");
            }

            var response = new byte[6 + length];
            Buffer.BlockCopy(header, 0, response, 0, 7);
            Buffer.BlockCopy(body, 1, response, 7, length - 1);
            return response;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"读取 Modbus 设备超时：{ipAddress}:{port}");
        }
    }

    private void WriteMbapHeader(byte[] buffer, ushort transactionId, ushort pduLength)
    {
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(0), transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(4), (ushort)(pduLength + 1));
        buffer[6] = _unitId;
    }

    private ushort NextTransactionId()
    {
        return unchecked(++_nextTransactionId);
    }

    private static ushort ToProtocolAddress(ushort register)
    {
        if (register < HoldingRegisterBase)
        {
            throw new ArgumentOutOfRangeException(nameof(register), register, "保持寄存器地址必须大于等于 40001。");
        }

        return (ushort)(register - HoldingRegisterBase);
    }
}
