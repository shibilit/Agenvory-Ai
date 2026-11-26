namespace Agenvory.Domain.Enums;

/// <summary>
/// Lifecycle of one agent's execution inside a run.
/// </summary>
public enum ExecutionStatus
{
    Pending = 0,
    Running = 1,
    Completed = 2,
    Failed = 3,
    Skipped = 4,
    Cancelled = 5
}
