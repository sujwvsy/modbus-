namespace ModbusTool.Domain.Devices;

public enum PollFailureKind
{
    None = 0,
    Network = 1,
    ProtocolOrData = 2
}
