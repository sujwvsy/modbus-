namespace ModbusTool.Domain.Devices;

public sealed record DeviceSnapshot(
    int DeviceId,
    string IpAddress,
    decimal? Voltage,
    decimal? Current,
    DeviceState State,
    DeviceOnlineState OnlineState,
    DateTimeOffset UpdatedAt,
    ushort? LastControlResultCode = null,
    string? ControlResultReadError = null,
    string? ControlProtectionMessage = null,
    bool IsTripAlarm = false,
    bool IsPollingSkipped = false,
    PollFailureKind PollFailureKind = PollFailureKind.None,
    string? CommunicationError = null,
    int RecoveryProbeAttemptCount = 0,
    int StateConfirmationAttempt = 0);
