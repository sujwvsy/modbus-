using System.Collections.ObjectModel;
using System.Globalization;
using ModbusTool.Domain.Devices;
using ModbusTool.Domain.Protocol;
using ModbusTool.Infrastructure.Automation;
using ModbusTool.Infrastructure.Configuration;
using ModbusTool.Infrastructure.Control;
using ModbusTool.Infrastructure.Logging;
using ModbusTool.Infrastructure.Polling;
using ModbusTool.Infrastructure.Monitoring;

namespace ModbusTool.ViewModels;

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private const int MaxImportantLogs = 20;
    private static readonly TimeSpan CommunicationFaultThreshold = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan OfflineThreshold = TimeSpan.FromSeconds(10);
    private readonly DevicePoller _poller;
    private readonly DeviceControlService _controlService;
    private readonly AutomationService _automationService;
    private readonly AppLogger _logger;
    private readonly AppSettingsStore? _settingsStore;
    private readonly DeviceRecoveryProbe? _recoveryProbe;
    private readonly TimeSpan _pollRoundInterval;
    private readonly Dictionary<string, DateTimeOffset> _communicationFailureStartedAt = new();
    private readonly Dictionary<string, CancellationTokenSource> _recoveryProbeCts = new();
    private readonly Dictionary<string, bool> _tripAlarmStates = new();
    private int _configurationVersion;
    private CancellationTokenSource? _automationCts;
    private CancellationTokenSource? _measurementPollingCts;
    private Task? _measurementPollingTask;
    private AppSettings _settings = new();
    private int _completedOpenCloseCount;
    private bool _isControlBusy;
    private bool _isAutomationRunning;
    private string _ipPrefixText = "192.168.100.1";
    private string _deviceCountText = "20";
    private string _portText = "502";
    private string _automationPeriodSecondsText = "1200";
    private string _automationButtonText = "自动化";
    private string _automationCountdownText = "倒计时：--";
    private string _statusText = "就绪";

    public MainViewModel(
        DevicePoller poller,
        DeviceControlService controlService,
        AutomationService automationService,
        AppLogger logger,
        TimeSpan? pollRoundInterval = null,
        AppSettingsStore? settingsStore = null,
        AppSettings? initialSettings = null,
        DeviceRecoveryProbe? recoveryProbe = null)
    {
        _poller = poller;
        _controlService = controlService;
        _automationService = automationService;
        _logger = logger;
        _settingsStore = settingsStore;
        _settings = initialSettings ?? new AppSettings();
        _recoveryProbe = recoveryProbe;
        _pollRoundInterval = pollRoundInterval ?? _settings.PollRoundInterval;

        ApplySettingsCommand = new RelayCommand(ApplySettingsAsync, CanRunControlCommand, onException: ReportCommandExceptionAsync);
        PollOnceCommand = new RelayCommand(PollOnceAsync, onException: ReportCommandExceptionAsync);
        CloseCommand = new RelayCommand(CloseAsync, CanRunControlCommand, onException: ReportCommandExceptionAsync);
        OpenCommand = new RelayCommand(OpenAsync, CanRunControlCommand, onException: ReportCommandExceptionAsync);
        ResetCommand = new RelayCommand(ResetAsync, CanRunControlCommand, onException: ReportCommandExceptionAsync);
        ToggleAutomationCommand = new RelayCommand(ToggleAutomationAsync, CanToggleAutomationCommand, allowConcurrentExecution: true, onException: ReportCommandExceptionAsync);
        ClearCountCommand = new RelayCommand(ClearCountAsync, CanRunControlCommand, onException: ReportCommandExceptionAsync);

        LoadSettingsIntoInputs();
        RebuildDevices();
    }

    public ObservableCollection<DeviceCardViewModel> Devices { get; } = new();

    public ObservableCollection<ImportantLogEntryViewModel> ImportantLogs { get; } = new();

    public RelayCommand ApplySettingsCommand { get; }

    public RelayCommand PollOnceCommand { get; }

    public RelayCommand CloseCommand { get; }

    public RelayCommand OpenCommand { get; }

    public RelayCommand ResetCommand { get; }

    public RelayCommand ToggleAutomationCommand { get; }

    public RelayCommand ClearCountCommand { get; }

    public int CompletedOpenCloseCount
    {
        get => _completedOpenCloseCount;
        set => SetProperty(ref _completedOpenCloseCount, value);
    }

    public bool IsAutomationRunning
    {
        get => _isAutomationRunning;
        private set
        {
            if (SetProperty(ref _isAutomationRunning, value))
            {
                AutomationButtonText = value ? "停止" : "自动化";
                RaiseCommandCanExecuteChanged();
            }
        }
    }

    public string IpPrefixText
    {
        get => _ipPrefixText;
        set => SetProperty(ref _ipPrefixText, value);
    }

    public string DeviceCountText
    {
        get => _deviceCountText;
        set => SetProperty(ref _deviceCountText, value);
    }

    public string PortText
    {
        get => _portText;
        set => SetProperty(ref _portText, value);
    }

    public string AutomationPeriodSecondsText
    {
        get => _automationPeriodSecondsText;
        set => SetProperty(ref _automationPeriodSecondsText, value);
    }

    public string AutomationButtonText
    {
        get => _automationButtonText;
        set => SetProperty(ref _automationButtonText, value);
    }

    public string AutomationCountdownText
    {
        get => _automationCountdownText;
        set => SetProperty(ref _automationCountdownText, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public void StartMeasurementPolling()
    {
        if (_measurementPollingTask is { IsCompleted: false })
        {
            return;
        }

        _measurementPollingCts = new CancellationTokenSource();
        _measurementPollingTask = RunMeasurementPollingAsync(_measurementPollingCts.Token);
    }

    public void StopMeasurementPolling()
    {
        _measurementPollingCts?.Cancel();
    }

    public void Dispose()
    {
        StopMeasurementPolling();
        _automationCts?.Cancel();
        _measurementPollingCts?.Dispose();
        _automationCts?.Dispose();
        CancelRecoveryProbes();
    }

    public async Task RefreshBreakerStatesOnceAsync(CancellationToken cancellationToken)
    {
        var snapshots = Devices.Select(ToSnapshot).ToArray();
        var result = await _controlService.ReadBreakerStatesAsync(snapshots, _settings.Port, cancellationToken);
        ApplyStateSnapshots(result);
    }

    private async Task ApplySettingsAsync()
    {
        if (!TryBuildSettings(out var settings, out var error))
        {
            StatusText = error;
            return;
        }

        _settings = settings;
        CancelRecoveryProbes();
        _configurationVersion++;
        RebuildDevices();
        if (_settingsStore is not null)
        {
            try
            {
                await _settingsStore.SaveAsync(settings, CancellationToken.None);
            }
            catch (Exception ex)
            {
                StatusText = "配置已应用，但保存失败；下次启动不会恢复本次设置";
                await ReportExceptionSafelyAsync("保存应用配置", ex);
                return;
            }
        }

        var configurationSummary = BuildConfigurationSummary(settings);
        await _logger.WriteAsync($"配置核对通过｜{configurationSummary}", CancellationToken.None);
        StatusText = $"配置已应用｜{configurationSummary}";
    }

    private void LoadSettingsIntoInputs()
    {
        IpPrefixText = _settings.StartIpAddress;
        DeviceCountText = _settings.DeviceCount.ToString(CultureInfo.InvariantCulture);
        PortText = _settings.Port.ToString(CultureInfo.InvariantCulture);
        AutomationPeriodSecondsText = _settings.AutomationPeriod.TotalSeconds.ToString(CultureInfo.InvariantCulture);
    }

    private async Task PollOnceAsync()
    {
        await PollMeasurementsAsync(CancellationToken.None);
        StartMeasurementPolling();
        StatusText = "电压电流已刷新";
    }

    private async Task RunMeasurementPollingAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await PollMeasurementsAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                await ReportExceptionSafelyAsync("测量轮询", ex);
                StatusText = "测量轮询异常，正在继续重试";
            }

            try
            {
                await Task.Delay(_pollRoundInterval, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task PollMeasurementsAsync(CancellationToken cancellationToken)
    {
        var snapshots = await _poller.PollOnceAsync(BuildIpAddresses(), _settings.Port, cancellationToken);
        await ApplyMeasurementSnapshotsAsync(snapshots, cancellationToken);
    }

    private async Task CloseAsync()
    {
        await RunExclusiveControlAsync(async () =>
        {
            var snapshots = Devices.Select(ToSnapshot).ToArray();
            var result = await _controlService.CloseAllAsync(
                snapshots,
                _settings.Port,
                CancellationToken.None,
                (snapshot, cancellationToken) => ApplyAndRecordControlResultAsync("合闸", DeviceState.Closed, snapshot, cancellationToken));
            ApplySnapshots(result);
            await _logger.WriteAsync("手动合闸完成", CancellationToken.None);
            StatusText = "合闸命令已同时下发并查询状态";
        });
    }

    private async Task OpenAsync()
    {
        await RunOpenBatchAsync("分闸", "手动分闸完成", "分闸命令已同时下发并查询状态");
    }

    private async Task ResetAsync()
    {
        await RunExclusiveControlAsync(async () =>
        {
            var snapshots = Devices.Select(ToSnapshot).ToArray();
            var result = await _controlService.ResetAllAsync(snapshots, _settings.Port, CancellationToken.None);
            ApplySnapshots(result);
            await RecordControlImportantLogsAsync(result, CancellationToken.None);
            await _logger.WriteAsync("复位分闸完成", CancellationToken.None);
            StatusText = "复位命令已下发，设备已按分闸状态回查";
        });
    }

    private async Task RunOpenBatchAsync(string actionName, string logMessage, string statusMessage)
    {
        await RunExclusiveControlAsync(async () =>
        {
            var snapshots = Devices.Select(ToSnapshot).ToArray();
            var result = await _controlService.OpenAllAsync(
                snapshots,
                _settings.Port,
                CancellationToken.None,
                (snapshot, cancellationToken) => ApplyAndRecordControlResultAsync(actionName, DeviceState.Open, snapshot, cancellationToken));
            ApplySnapshots(result);
            await _logger.WriteAsync(logMessage, CancellationToken.None);
            StatusText = statusMessage;
        });
    }

    private async Task ToggleAutomationAsync()
    {
        if (IsAutomationRunning)
        {
            _automationCts?.Cancel();
            StatusText = "正在停止自动化";
            return;
        }

        _automationCts = new CancellationTokenSource();
        IsAutomationRunning = true;

        try
        {
            while (!_automationCts.Token.IsCancellationRequested)
            {
                var snapshots = Devices.Select(ToSnapshot).ToArray();
                var result = await _automationService.RunOneCycleAsync(
                    snapshots,
                    _settings.Port,
                    _settings.AutomationPeriod,
                    _automationCts.Token,
                    CountdownDelayAsync,
                    async (afterClose, cancellationToken) =>
                    {
                        ApplySnapshots(afterClose);
                        await RecordAutomationCloseLogsAsync(afterClose, cancellationToken);
                    },
                    async (afterOpen, cancellationToken) =>
                    {
                        ApplySnapshots(afterOpen);
                        await RecordAutomationOpenLogsAsync(afterOpen, cancellationToken);
                    });

                ApplySnapshots(result.AfterOpen);
                CompletedOpenCloseCount = _automationService.CompletedOpenCloseCount;
                await _logger.WriteAsync($"自动化周期完成，累计次数={CompletedOpenCloseCount}", CancellationToken.None);
                StatusText = "自动化周期完成";
            }
        }
        catch (OperationCanceledException)
        {
            await _logger.WriteAsync("自动化已停止", CancellationToken.None);
            StatusText = "自动化已停止，再次点击将从新周期开始";
        }
        finally
        {
            AutomationCountdownText = "倒计时：--";
            IsAutomationRunning = false;
        }
    }

    private async Task CountdownDelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        var remaining = delay;
        while (remaining > TimeSpan.Zero)
        {
            var seconds = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
            AutomationCountdownText = $"倒计时：{seconds}s";

            var step = remaining > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : remaining;
            await Task.Delay(step, cancellationToken);
            remaining -= step;
        }

        AutomationCountdownText = "倒计时：0s";
    }

    private async Task ClearCountAsync()
    {
        var before = _automationService.CompletedOpenCloseCount;
        _automationService.ClearCount();
        CompletedOpenCloseCount = 0;
        await _logger.WriteAsync($"清零累计分合闸次数，清零前={before}，清零后=0", CancellationToken.None);
        StatusText = "累计次数已清零";
    }

    private async Task RunExclusiveControlAsync(Func<Task> action)
    {
        if (!CanRunControlCommand())
        {
            return;
        }

        SetControlBusy(true);
        try
        {
            await action();
        }
        finally
        {
            SetControlBusy(false);
        }
    }

    private bool CanRunControlCommand()
    {
        return !_isControlBusy && !IsAutomationRunning;
    }

    private bool CanToggleAutomationCommand()
    {
        return IsAutomationRunning || !_isControlBusy;
    }

    private void SetControlBusy(bool value)
    {
        if (_isControlBusy == value)
        {
            return;
        }

        _isControlBusy = value;
        RaiseCommandCanExecuteChanged();
    }

    private void RaiseCommandCanExecuteChanged()
    {
        ApplySettingsCommand.RaiseCanExecuteChanged();
        CloseCommand.RaiseCanExecuteChanged();
        OpenCommand.RaiseCanExecuteChanged();
        ResetCommand.RaiseCanExecuteChanged();
        ToggleAutomationCommand.RaiseCanExecuteChanged();
        ClearCountCommand.RaiseCanExecuteChanged();
    }

    private bool TryBuildSettings(out AppSettings settings, out string error)
    {
        settings = _settings;
        error = "";

        if (!TryParseIpAddress(IpPrefixText, out var octets))
        {
            error = "起始IP必须是完整 IPv4，例如 192.168.1.134";
            return false;
        }

        if (!int.TryParse(DeviceCountText, out var deviceCount) || deviceCount < 1 || deviceCount > 254)
        {
            error = "设备数量必须是 1-254";
            return false;
        }

        if (octets[3] + deviceCount - 1 > 254)
        {
            error = "起始IP和设备数量不能超过当前网段的 .254";
            return false;
        }

        if (!int.TryParse(PortText, out var port) || port < 1 || port > 65535)
        {
            error = "端口必须是 1-65535";
            return false;
        }

        if (!double.TryParse(AutomationPeriodSecondsText, out var automationSeconds) || automationSeconds < 0)
        {
            error = "自动化周期必须大于等于 0 秒";
            return false;
        }

        settings = _settings with
        {
            StartIpAddress = IpPrefixText.Trim(),
            DeviceCount = deviceCount,
            Port = port,
            AutomationPeriod = TimeSpan.FromSeconds(automationSeconds)
        };
        return true;
    }

    private static bool TryParseIpAddress(string value, out int[] octets)
    {
        octets = Array.Empty<int>();
        var parts = value.Trim().Split('.');
        if (parts.Length != 4)
        {
            return false;
        }

        var parsed = new int[4];
        for (var index = 0; index < parts.Length; index++)
        {
            if (!int.TryParse(parts[index], out var octet) || octet < 0 || octet > 255)
            {
                return false;
            }

            parsed[index] = octet;
        }

        if (parsed[3] < 1 || parsed[3] > 254)
        {
            return false;
        }

        octets = parsed;
        return true;
    }

    private void RebuildDevices()
    {
        Devices.Clear();
        _communicationFailureStartedAt.Clear();
        _tripAlarmStates.Clear();
        foreach (var ip in BuildIpAddresses())
        {
            var vm = new DeviceCardViewModel();
            vm.Update(new DeviceSnapshot(Devices.Count + 1, ip, null, null, DeviceState.Unknown, DeviceOnlineState.Offline, DateTimeOffset.Now));
            Devices.Add(vm);
        }
    }

    private static string BuildConfigurationSummary(AppSettings settings)
    {
        var lastOctet = int.Parse(settings.StartIpAddress.Split('.')[3], CultureInfo.InvariantCulture) + settings.DeviceCount - 1;
        var prefix = settings.StartIpAddress[..settings.StartIpAddress.LastIndexOf('.')];
        return $"起始IP={settings.StartIpAddress}｜结束IP={prefix}.{lastOctet}｜设备数量={settings.DeviceCount}｜端口={settings.Port}";
    }

    private void CancelRecoveryProbes()
    {
        foreach (var cts in _recoveryProbeCts.Values)
        {
            cts.Cancel();
            cts.Dispose();
        }

        _recoveryProbeCts.Clear();
    }

    private IReadOnlyList<string> BuildIpAddresses()
    {
        if (!TryParseIpAddress(_settings.StartIpAddress, out var octets))
        {
            return Array.Empty<string>();
        }

        return Enumerable.Range(octets[3], _settings.DeviceCount)
            .Select(last => $"{octets[0]}.{octets[1]}.{octets[2]}.{last}")
            .ToArray();
    }

    private void ApplySnapshots(IReadOnlyList<DeviceSnapshot> snapshots)
    {
        for (var index = 0; index < snapshots.Count && index < Devices.Count; index++)
        {
            if (snapshots[index].UpdatedAt < Devices[index].UpdatedAt)
            {
                continue;
            }

            Devices[index].Update(snapshots[index]);
        }
    }

    private void ApplyStateSnapshots(IReadOnlyList<DeviceSnapshot> snapshots)
    {
        for (var index = 0; index < snapshots.Count && index < Devices.Count; index++)
        {
            Devices[index].UpdateState(snapshots[index]);
        }
    }

    private async Task ApplyMeasurementSnapshotsAsync(IReadOnlyList<DeviceSnapshot> snapshots, CancellationToken cancellationToken)
    {
        for (var index = 0; index < snapshots.Count && index < Devices.Count; index++)
        {
            if (!string.Equals(snapshots[index].IpAddress, Devices[index].IpAddress, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (snapshots[index].IsPollingSkipped)
            {
                continue;
            }

            var previousOnlineState = Devices[index].OnlineState;

            if (snapshots[index].PollFailureKind == PollFailureKind.Network)
            {
                var startedAt = _communicationFailureStartedAt.TryGetValue(snapshots[index].IpAddress, out var current)
                    ? current
                    : snapshots[index].UpdatedAt;
                _communicationFailureStartedAt[snapshots[index].IpAddress] = startedAt;
                var duration = snapshots[index].UpdatedAt - startedAt;
                var nextState = duration >= OfflineThreshold
                    ? DeviceOnlineState.Offline
                    : duration >= CommunicationFaultThreshold
                        ? DeviceOnlineState.CommunicationFault
                        : DeviceOnlineState.CommunicationError;
                var failedSnapshot = snapshots[index] with { OnlineState = nextState };
                Devices[index].Update(failedSnapshot);

                if (previousOnlineState != nextState)
                {
                    var message = nextState switch
                    {
                        DeviceOnlineState.CommunicationError => $"通信异常开始｜原因={failedSnapshot.CommunicationError}",
                        DeviceOnlineState.CommunicationFault => $"通信故障｜持续={duration:hh\\:mm\\:ss\\.fff}",
                        _ => $"通信离线｜持续={duration:hh\\:mm\\:ss\\.fff}"
                    };
                    await AddImportantLogAsync(failedSnapshot.DeviceId, failedSnapshot.IpAddress, message, cancellationToken);
                }

                if (nextState != DeviceOnlineState.Offline)
                {
                    await StartRecoveryProbeAsync(failedSnapshot, _configurationVersion);
                }

                continue;
            }

            if (_communicationFailureStartedAt.Remove(snapshots[index].IpAddress, out var failedAt) && previousOnlineState != DeviceOnlineState.Online)
            {
                var duration = snapshots[index].UpdatedAt - failedAt;
                await AddImportantLogAsync(
                    snapshots[index].DeviceId,
                    snapshots[index].IpAddress,
                    $"恢复在线｜来源=常规轮询｜异常持续={duration:hh\\:mm\\:ss\\.fff}",
                    cancellationToken);
            }

            Devices[index].Update(snapshots[index]);
            await RecordTripAlarmIfNeededAsync(snapshots[index], cancellationToken);

        }
    }

    private async Task StartRecoveryProbeAsync(DeviceSnapshot snapshot, int configurationVersion)
    {
        if (_recoveryProbe is null || _recoveryProbeCts.ContainsKey(snapshot.IpAddress))
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _recoveryProbeCts[snapshot.IpAddress] = cts;
        await AddImportantLogAsync(
            snapshot.DeviceId,
            snapshot.IpAddress,
            $"后台探测启动｜异常开始时间={snapshot.UpdatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}",
            CancellationToken.None);
        _ = _recoveryProbe.ProbeUntilRecoveredAsync(snapshot.DeviceId, snapshot.IpAddress, _settings.Port, async recovered =>
        {
            _recoveryProbeCts.Remove(recovered.IpAddress, out var completed);
            completed?.Dispose();
            var hadStartedAt = _communicationFailureStartedAt.Remove(recovered.IpAddress, out var startedAt);
            var duration = hadStartedAt ? recovered.UpdatedAt - startedAt : TimeSpan.Zero;
            var index = recovered.DeviceId - 1;
            if (configurationVersion == _configurationVersion &&
                index >= 0 && index < Devices.Count &&
                string.Equals(Devices[index].IpAddress, recovered.IpAddress, StringComparison.OrdinalIgnoreCase))
            {
                Devices[index].Update(recovered);
                await AddImportantLogAsync(
                    recovered.DeviceId,
                    recovered.IpAddress,
                    $"恢复在线｜来源=后台探测｜异常开始时间={startedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}｜异常持续={duration:hh\\:mm\\:ss\\.fff}｜探测次数={recovered.RecoveryProbeAttemptCount}｜40906={DescribeState(recovered.State)}｜40907={recovered.LastControlResultCode?.ToString() ?? "未读取"}（{(recovered.LastControlResultCode is { } code ? IpdsM1ValueConverter.DescribeControlResult(code) : "未读取")}）",
                    CancellationToken.None);
            }
        }, cts.Token);
    }

    private async Task RecordControlImportantLogsAsync(IReadOnlyList<DeviceSnapshot> snapshots, CancellationToken cancellationToken)
    {
        foreach (var snapshot in snapshots)
        {
            await RecordControlResultAsync("复位分闸", DeviceState.Open, snapshot, cancellationToken);
        }
    }

    private async Task ApplyAndRecordControlResultAsync(
        string actionName,
        DeviceState expectedState,
        DeviceSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        var index = snapshot.DeviceId - 1;
        if (index >= 0 && index < Devices.Count && snapshot.UpdatedAt >= Devices[index].UpdatedAt)
        {
            Devices[index].Update(snapshot);
        }

        await RecordControlResultAsync(actionName, expectedState, snapshot, cancellationToken);
    }

    private async Task RecordControlResultAsync(
        string actionName,
        DeviceState expectedState,
        DeviceSnapshot snapshot,
        CancellationToken cancellationToken)
    {
            await _logger.WriteAsync(snapshot.UpdatedAt.ToLocalTime(), BuildControlCompletionLog(actionName, expectedState, snapshot), cancellationToken);

            if (snapshot.ControlResultReadError is not null)
            {
                await _logger.WriteAsync($"设备 {snapshot.DeviceId:00} {snapshot.IpAddress} {snapshot.ControlResultReadError}", cancellationToken);
            }

            if (snapshot.ControlProtectionMessage is not null)
            {
                await _logger.WriteAsync(
                    $"设备 {snapshot.DeviceId:00} {snapshot.IpAddress} {snapshot.ControlProtectionMessage}",
                    cancellationToken);

                if (!snapshot.ControlProtectionMessage.StartsWith("命令后40906读取失败", StringComparison.Ordinal))
                {
                    await AddImportantLogAsync(
                        snapshot.DeviceId,
                        snapshot.IpAddress,
                        snapshot.ControlProtectionMessage,
                        cancellationToken);
                }
            }

            await RecordTripAlarmIfNeededAsync(snapshot, cancellationToken);

            if (snapshot.LastControlResultCode == 3)
            {
                await AddImportantLogAsync(
                    snapshot.DeviceId,
                    snapshot.IpAddress,
                    "40907=3，执行动作无效或信号故障",
                    cancellationToken);
            }
    }

    private static string BuildControlCompletionLog(string actionName, DeviceState expectedState, DeviceSnapshot snapshot)
    {
        var state = snapshot.State == DeviceState.Unknown
            ? $"未读取（{GetControlReadFailureReason(snapshot)}）"
            : DescribeState(snapshot.State);
        var result = snapshot.LastControlResultCode is { } code
            ? $"{code}（{ModbusTool.Domain.Protocol.IpdsM1ValueConverter.DescribeControlResult(code)}）"
            : snapshot.ControlResultReadError is null ? "未读取" : $"未读取（{snapshot.ControlResultReadError}）";
        var completed = snapshot.OnlineState == DeviceOnlineState.Online &&
            snapshot.State == expectedState &&
            snapshot.ControlProtectionMessage is null;
        var outcome = snapshot.ControlProtectionMessage ?? snapshot.ControlResultReadError ??
            (snapshot.OnlineState == DeviceOnlineState.Online ? "确认成功" : snapshot.CommunicationError ?? "通信异常");
        if (completed && snapshot.StateConfirmationAttempt > 1)
        {
            outcome = $"第{snapshot.StateConfirmationAttempt}次回读确认成功";
        }

        return $"设备{snapshot.DeviceId:00}｜{actionName}{(completed ? "完成" : "失败")}｜40906={state}｜40907={result}｜结果={outcome}";
    }

    private static string GetControlReadFailureReason(DeviceSnapshot snapshot)
    {
        var message = snapshot.ControlProtectionMessage ?? snapshot.CommunicationError ?? "状态未知";
        var separator = message.LastIndexOf('：');
        return separator >= 0 && separator < message.Length - 1 ? message[(separator + 1)..] : message;
    }

    private async Task RecordAutomationCloseLogsAsync(IReadOnlyList<DeviceSnapshot> snapshots, CancellationToken cancellationToken)
    {
        foreach (var snapshot in snapshots)
        {
            if (IsControlSucceeded(snapshot, DeviceState.Closed))
            {
                var confirmationSuffix = snapshot.StateConfirmationAttempt > 1
                    ? $"｜第{snapshot.StateConfirmationAttempt}次回读确认成功"
                    : string.Empty;
                await _logger.WriteAsync(
                    $"自动化合闸成功｜设备{snapshot.DeviceId:00}｜IP={snapshot.IpAddress}｜40906=合闸｜40907={snapshot.LastControlResultCode}{confirmationSuffix}",
                    cancellationToken);
            }
            else
            {
                await RecordAutomationControlFailureAsync("合闸", snapshot, DeviceState.Closed, cancellationToken);
            }

            await RecordTripAlarmIfNeededAsync(snapshot, cancellationToken);
        }
    }

    private async Task RecordAutomationOpenLogsAsync(IReadOnlyList<DeviceSnapshot> snapshots, CancellationToken cancellationToken)
    {
        var failedSnapshots = snapshots.Where(snapshot => !IsControlSucceeded(snapshot, DeviceState.Open)).ToArray();
        if (failedSnapshots.Length == 0)
        {
            await _logger.WriteAsync($"自动化分闸成功｜全部 {snapshots.Count} 台设备已回查为分闸", cancellationToken);
        }
        else
        {
            foreach (var snapshot in failedSnapshots)
            {
                await RecordAutomationControlFailureAsync("分闸", snapshot, DeviceState.Open, cancellationToken);
            }
        }

        foreach (var snapshot in snapshots)
        {
            await RecordTripAlarmIfNeededAsync(snapshot, cancellationToken);
        }
    }

    private async Task RecordAutomationControlFailureAsync(
        string actionName,
        DeviceSnapshot snapshot,
        DeviceState expectedState,
        CancellationToken cancellationToken)
    {
        var reason = GetControlFailureReason(snapshot, expectedState);
        if (snapshot.OnlineState == DeviceOnlineState.Offline)
        {
            await _logger.WriteAsync(
                $"自动化{actionName}跳过｜设备{snapshot.DeviceId:00}｜IP={snapshot.IpAddress}｜原因=设备离线",
                cancellationToken);
            return;
        }

        await AddImportantLogAsync(
            snapshot.DeviceId,
            snapshot.IpAddress,
            $"自动化{actionName}失败｜40906={DescribeState(snapshot.State)}｜40907={snapshot.LastControlResultCode?.ToString() ?? "未读取"}｜原因={reason}",
            cancellationToken);
    }

    private static bool IsControlSucceeded(DeviceSnapshot snapshot, DeviceState expectedState)
    {
        return snapshot.OnlineState == DeviceOnlineState.Online &&
               snapshot.State == expectedState &&
               snapshot.ControlProtectionMessage is null &&
               snapshot.ControlResultReadError is null &&
               snapshot.LastControlResultCode != 3;
    }

    private static string GetControlFailureReason(DeviceSnapshot snapshot, DeviceState expectedState)
    {
        if (snapshot.ControlProtectionMessage is not null)
        {
            return snapshot.ControlProtectionMessage;
        }

        if (snapshot.ControlResultReadError is not null)
        {
            return snapshot.ControlResultReadError;
        }

        if (snapshot.LastControlResultCode == 3)
        {
            return "40907=3，执行动作无效或信号故障";
        }

        if (snapshot.State != expectedState)
        {
            return $"40906回查为{DescribeState(snapshot.State)}，未达到目标状态{DescribeState(expectedState)}";
        }

        return "控制结果未确认";
    }

    private static string DescribeState(DeviceState state)
    {
        return state switch
        {
            DeviceState.Open => "分闸",
            DeviceState.Closed => "合闸",
            _ => "未知"
        };
    }

    private async Task RecordTripAlarmIfNeededAsync(DeviceSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (snapshot.OnlineState != DeviceOnlineState.Online)
        {
            return;
        }

        var hadAlarm = _tripAlarmStates.TryGetValue(snapshot.IpAddress, out var previous) && previous;
        _tripAlarmStates[snapshot.IpAddress] = snapshot.IsTripAlarm;

        if (snapshot.IsTripAlarm && !hadAlarm)
        {
            await AddImportantLogAsync(
                snapshot.DeviceId,
                snapshot.IpAddress,
                "\u7a7a\u5f00\u8131\u6263\u5668\u62a5\u8b66",
                cancellationToken);
        }
    }

    private async Task AddImportantLogAsync(int deviceId, string ipAddress, string message, CancellationToken cancellationToken)
    {
        var entry = new ImportantLogEntryViewModel(DateTimeOffset.Now, deviceId, ipAddress, message);
        ImportantLogs.Add(entry);

        while (ImportantLogs.Count > MaxImportantLogs)
        {
            ImportantLogs.RemoveAt(0);
        }

        await _logger.WriteImportantAsync(entry.Timestamp, entry.DeviceId, entry.IpAddress, entry.Message, entry.DisplayText, cancellationToken);
    }

    private async Task ReportCommandExceptionAsync(Exception exception)
    {
        StatusText = "操作异常，详情已写入日志";
        await ReportExceptionSafelyAsync("界面命令", exception);
    }

    private async Task ReportExceptionSafelyAsync(string context, Exception exception)
    {
        try
        {
            await _logger.WriteExceptionAsync(context, exception, CancellationToken.None);
        }
        catch
        {
        }
    }

    private static DeviceSnapshot ToSnapshot(DeviceCardViewModel vm)
    {
        return new DeviceSnapshot(vm.DeviceId, vm.IpAddress, null, null, vm.State, vm.OnlineState, DateTimeOffset.Now);
    }
}
