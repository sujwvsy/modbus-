namespace ModbusTool.ViewModels;

public sealed record ImportantLogEntryViewModel(
    DateTimeOffset Timestamp,
    int DeviceId,
    string IpAddress,
    string Message)
{
    public string DisplayText => $"{Timestamp:yyyy-MM-dd HH:mm:ss}  设备 {DeviceId:00}  {IpAddress}  {Message}";
}
