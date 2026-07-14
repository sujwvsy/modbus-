namespace ModbusTool.Domain.Control;

public sealed record ControlDecision(bool Allowed, string Reason);
