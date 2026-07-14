using ModbusTool.Domain.Devices;

namespace ModbusTool.ViewModels;

public sealed class DeviceCardViewModel : ObservableObject
{
    private int _deviceId;
    private string _ipAddress = "";
    private string _voltageText = "-- V";
    private string _currentText = "-- A";
    private string _stateText = "\u672a\u77e5";
    private string _stateIndicatorText = "\u672a\u77e5";
    private string _onlineText = "\u79bb\u7ebf";
    private DeviceState _state = DeviceState.Unknown;
    private DeviceOnlineState _onlineState = DeviceOnlineState.Offline;
    private DateTimeOffset _updatedAt;
    private bool _isClosedIndicatorActive;
    private bool _isOpenIndicatorActive;

    public int DeviceId
    {
        get => _deviceId;
        set => SetProperty(ref _deviceId, value);
    }

    public string IpAddress
    {
        get => _ipAddress;
        set => SetProperty(ref _ipAddress, value);
    }

    public string VoltageText
    {
        get => _voltageText;
        set => SetProperty(ref _voltageText, value);
    }

    public string CurrentText
    {
        get => _currentText;
        set => SetProperty(ref _currentText, value);
    }

    public string StateText
    {
        get => _stateText;
        set => SetProperty(ref _stateText, value);
    }

    public string StateIndicatorText
    {
        get => _stateIndicatorText;
        set => SetProperty(ref _stateIndicatorText, value);
    }

    public string OnlineText
    {
        get => _onlineText;
        set => SetProperty(ref _onlineText, value);
    }

    public DeviceState State
    {
        get => _state;
        private set => SetProperty(ref _state, value);
    }

    public DeviceOnlineState OnlineState
    {
        get => _onlineState;
        private set
        {
            if (SetProperty(ref _onlineState, value))
            {
                OnPropertyChanged(nameof(IsOnline));
                OnPropertyChanged(nameof(IsOffline));
                OnPropertyChanged(nameof(IsCommunicationError));
            }
        }
    }

    public bool IsOnline => OnlineState == DeviceOnlineState.Online;

    public bool IsOffline => OnlineState == DeviceOnlineState.Offline;

    public bool IsCommunicationError => OnlineState == DeviceOnlineState.CommunicationError;

    public bool IsStateClosed => OnlineState == DeviceOnlineState.Online && State == DeviceState.Closed;

    public bool IsStateOpen => OnlineState == DeviceOnlineState.Online && State == DeviceState.Open;

    public bool IsStateOffline => OnlineState == DeviceOnlineState.Offline;

    public DateTimeOffset UpdatedAt
    {
        get => _updatedAt;
        private set => SetProperty(ref _updatedAt, value);
    }

    public bool IsClosedIndicatorActive
    {
        get => _isClosedIndicatorActive;
        private set => SetProperty(ref _isClosedIndicatorActive, value);
    }

    public bool IsOpenIndicatorActive
    {
        get => _isOpenIndicatorActive;
        private set => SetProperty(ref _isOpenIndicatorActive, value);
    }

    public void Update(DeviceSnapshot snapshot)
    {
        UpdateMeasurement(snapshot);
        UpdateState(snapshot);
    }

    public void UpdateMeasurement(DeviceSnapshot snapshot)
    {
        DeviceId = snapshot.DeviceId;
        IpAddress = snapshot.IpAddress;
        VoltageText = snapshot.Voltage is null ? "-- V" : $"{snapshot.Voltage:0.##} V";
        CurrentText = snapshot.Current is null ? "-- A" : $"{snapshot.Current:0.##} A";
        UpdatedAt = snapshot.UpdatedAt;
        OnlineState = snapshot.OnlineState;
        OnlineText = snapshot.OnlineState == DeviceOnlineState.Online ? "\u5728\u7ebf" : "\u79bb\u7ebf";
        if (snapshot.OnlineState == DeviceOnlineState.CommunicationError)
        {
            OnlineText = "通信异常";
        }
    }

    public void UpdateState(DeviceSnapshot snapshot)
    {
        DeviceId = snapshot.DeviceId;
        IpAddress = snapshot.IpAddress;
        UpdatedAt = snapshot.UpdatedAt;
        OnlineState = snapshot.OnlineState;
        OnlineText = snapshot.OnlineState == DeviceOnlineState.Online ? "\u5728\u7ebf" : "\u79bb\u7ebf";
        if (snapshot.OnlineState == DeviceOnlineState.CommunicationError)
        {
            OnlineText = "通信异常";
        }
        State = snapshot.State;
        StateText = snapshot.State switch
        {
            DeviceState.Open => "\u5206\u95f8",
            DeviceState.Closed => "\u5408\u95f8",
            _ => "\u672a\u77e5"
        };
        StateIndicatorText = snapshot.OnlineState == DeviceOnlineState.Offline ? "\u79bb\u7ebf" : StateText;
        IsClosedIndicatorActive = snapshot.OnlineState == DeviceOnlineState.Online && snapshot.State == DeviceState.Closed;
        IsOpenIndicatorActive = snapshot.OnlineState == DeviceOnlineState.Online && snapshot.State == DeviceState.Open;
        OnPropertyChanged(nameof(IsStateClosed));
        OnPropertyChanged(nameof(IsStateOpen));
        OnPropertyChanged(nameof(IsStateOffline));
    }
}
