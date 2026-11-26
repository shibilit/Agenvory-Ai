namespace Agenvory.Domain.Enums;

/// <summary>
/// Where a human approval request stands.
/// </summary>
public enum ApprovalStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,

    /// <summary>Nobody answered before the run gave up waiting.</summary>
    Expired = 3
}
