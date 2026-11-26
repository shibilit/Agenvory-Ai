namespace Agenvory.Domain.Enums;

/// <summary>
/// Lifecycle of a single multi-agent run (one user request).
/// </summary>
public enum RunStatus
{
    Pending = 0,
    Queued = 1,
    Running = 2,
    AwaitingApproval = 3,
    Completed = 4,
    Failed = 5,
    Cancelled = 6
}
