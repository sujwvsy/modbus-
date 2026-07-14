using ModbusTool.Domain.Devices;

namespace ModbusTool.Domain.Protocol;

public static class IpdsM1ValueConverter
{
    public static decimal ToCurrentAmps(ushort raw)
    {
        return raw / 100m;
    }

    public static decimal ToVoltageVolts(ushort raw)
    {
        return raw / 100m;
    }

    public static DeviceState ToDeviceState(ushort raw)
    {
        return (raw & 0b1) == 1 ? DeviceState.Closed : DeviceState.Open;
    }

    public static bool HasTripAlarm(ushort raw)
    {
        return (raw & 0b10) == 0;
    }

    public static string DescribeControlResult(ushort raw)
    {
        return raw switch
        {
            0 => "正常执行",
            1 => "执行器忙，命令间隔时间过短",
            2 => "已处于当前执行状态，命令被忽略",
            3 => "执行动作无效或信号故障",
            _ => $"未知执行状态({raw})"
        };
    }
}
