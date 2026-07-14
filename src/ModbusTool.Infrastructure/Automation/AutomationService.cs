using ModbusTool.Domain.Devices;
using ModbusTool.Infrastructure.Control;

namespace ModbusTool.Infrastructure.Automation;

public sealed class AutomationService
{
    private readonly DeviceControlService _controlService;

    public AutomationService(DeviceControlService controlService)
    {
        _controlService = controlService;
    }

    public int CompletedOpenCloseCount { get; private set; }

    public int SuccessfulOpenCloseCount { get; private set; }

    public async Task<AutomationCycleResult> RunOneCycleAsync(
        IReadOnlyList<DeviceSnapshot> devices,
        int port,
        TimeSpan automationPeriod,
        CancellationToken cancellationToken,
        Func<TimeSpan, CancellationToken, Task>? waitAsync = null,
        Func<IReadOnlyList<DeviceSnapshot>, CancellationToken, Task>? onCloseCompletedAsync = null,
        Func<IReadOnlyList<DeviceSnapshot>, CancellationToken, Task>? onOpenCompletedAsync = null)
    {
        waitAsync ??= Task.Delay;
        cancellationToken.ThrowIfCancellationRequested();
        var afterClose = await _controlService.CloseAllAsync(devices, port, cancellationToken);

        if (onCloseCompletedAsync is not null)
        {
            await onCloseCompletedAsync(afterClose, cancellationToken);
        }

        if (automationPeriod > TimeSpan.Zero)
        {
            await waitAsync(automationPeriod, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var afterOpen = await _controlService.OpenAllAsync(afterClose, port, cancellationToken);

        CompletedOpenCloseCount++;
        if (afterClose.All(snapshot => snapshot.OnlineState == DeviceOnlineState.Online && snapshot.State == DeviceState.Closed && snapshot.ControlProtectionMessage is null) &&
            afterOpen.All(snapshot => snapshot.OnlineState == DeviceOnlineState.Online && snapshot.State == DeviceState.Open && snapshot.ControlProtectionMessage is null))
        {
            SuccessfulOpenCloseCount++;
        }

        if (onOpenCompletedAsync is not null)
        {
            await onOpenCompletedAsync(afterOpen, cancellationToken);
        }

        if (automationPeriod > TimeSpan.Zero)
        {
            await waitAsync(automationPeriod, cancellationToken);
        }

        return new AutomationCycleResult(afterClose, afterOpen);
    }

    public void ClearCount()
    {
        CompletedOpenCloseCount = 0;
        SuccessfulOpenCloseCount = 0;
    }
}

public sealed record AutomationCycleResult(
    IReadOnlyList<DeviceSnapshot> AfterClose,
    IReadOnlyList<DeviceSnapshot> AfterOpen);
