namespace ModbusTool.Domain.Devices;

public enum DeviceOnlineState
{
    Offline = 0,
    Online = 1,
    CommunicationError = 2,
    CommunicationFault = 3
}
