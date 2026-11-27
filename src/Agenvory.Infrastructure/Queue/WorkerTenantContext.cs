using Agenvory.Application.Interfaces;

namespace Agenvory.Infrastructure.Queue;

/// <summary>
/// The tenant for one run's execution scope, set once by the processor after it knows
/// which organization the claimed run belongs to.
/// </summary>
/// <remarks>
/// <para>
/// A worker has no ambient tenant the way an HTTP request does — it discovers one per
/// job. So this is settable, which makes the order of operations load-bearing:
/// <c>AppDbContext</c> captures the organization id in its constructor, so the tenant
/// has to be set before anything resolves a context in that scope.
/// </para>
/// <para>
/// Both failure modes therefore throw rather than guess. Reading it unset throws
/// instead of returning <c>Guid.Empty</c>, which would quietly match no rows and look
/// like an empty database. Setting it twice throws instead of silently re-pointing a
/// scope that may already hold a context bound to the first tenant — the one way a run
/// could end up writing into the wrong organization.
/// </para>
/// </remarks>
public sealed class WorkerTenantContext : ITenantContext
{
    private Guid? _organizationId;

    public Guid OrganizationId =>
        _organizationId
        ?? throw new InvalidOperationException(
            "No tenant has been set for this scope. A worker resolves its tenant from " +
            "the run it claimed, so SetOrganization must be called before anything that " +
            "touches tenant-scoped data.");

    public void SetOrganization(Guid organizationId)
    {
        if (organizationId == Guid.Empty)
        {
            throw new ArgumentException(
                "A run's organization id cannot be empty.", nameof(organizationId));
        }

        if (_organizationId is { } existing)
        {
            throw new InvalidOperationException(
                $"This scope is already bound to organization {existing}. Each run gets " +
                "its own scope; reusing one would risk writing a run's results into " +
                "another tenant.");
        }

        _organizationId = organizationId;
    }
}
