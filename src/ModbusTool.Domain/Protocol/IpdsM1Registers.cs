namespace ModbusTool.Domain.Protocol;

public static class IpdsM1Registers
{
    public const ushort CurrentRegister = 40001;
    public const ushort VoltageRegister = 40002;
    public const ushort CloseRegister = 40901;
    public const ushort OpenRegister = 40902;
    public const ushort BreakerStateRegister = 40906;
    public const ushort ControlResultRegister = 40907;

    public const ushort CloseCommandValue = 0x5AA5;
    public const ushort OpenCommandValue = 0xAA55;
}
