using ModbusTool.Domain.Devices;

namespace ModbusTool.Domain.Control;

public static class ControlGuard
{
    public static ControlDecision CanClose(DeviceSnapshot snapshot)
    {
        if (snapshot.OnlineState != DeviceOnlineState.Online)
        {
            if (snapshot.OnlineState == DeviceOnlineState.CommunicationError)
            {
                return new ControlDecision(false, "设备通信异常，禁止合闸");
            }

            return new ControlDecision(false, "设备离线，禁止合闸");
        }

        if (snapshot.State == DeviceState.Closed)
        {
            return new ControlDecision(false, "设备已合闸，禁止重复合闸");
        }

        if (snapshot.State == DeviceState.Unknown)
        {
            return new ControlDecision(false, "分合闸状态未知，禁止自动合闸");
        }

        return new ControlDecision(true, "允许合闸");
    }

    public static ControlDecision CanOpen(DeviceSnapshot snapshot)
    {
        if (snapshot.OnlineState != DeviceOnlineState.Online)
        {
            if (snapshot.OnlineState == DeviceOnlineState.CommunicationError)
            {
                return new ControlDecision(false, "设备通信异常，禁止分闸");
            }

            return new ControlDecision(false, "设备离线，禁止分闸");
        }

        return new ControlDecision(true, "允许分闸");
    }
}
