namespace ModbusTool.Infrastructure.Configuration;

public sealed record AppSettings
{
    public string StartIpAddress { get; init; } = "192.168.100.1";

    public int DeviceCount { get; init; } = 20;

    public int Port { get; init; } = 502;

    public TimeSpan PollRoundInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    public TimeSpan AutomationPeriod { get; init; } = TimeSpan.FromMinutes(20);
}
