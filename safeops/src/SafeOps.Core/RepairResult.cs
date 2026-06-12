namespace SafeOps.Core;

public sealed record RepairResult(
    string Component,
    bool Repaired,
    string Message);
