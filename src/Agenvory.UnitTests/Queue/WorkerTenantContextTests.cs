using Agenvory.Infrastructure.Queue;

namespace Agenvory.UnitTests.Queue;

/// <summary>
/// The worker's per-run tenant binding.
/// </summary>
/// <remarks>
/// Both failure modes here are cross-tenant hazards rather than ordinary bugs, so both
/// throw. A worker has no ambient tenant the way an HTTP request does — it discovers
/// one per claimed run — and <c>AppDbContext</c> captures the organization id in its
/// constructor, which makes the order of operations load-bearing.
/// </remarks>
public class WorkerTenantContextTests
{
    private static readonly Guid Organization =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public void OrganizationId_IsAvailableOnceSet()
    {
        var tenant = new WorkerTenantContext();

        tenant.SetOrganization(Organization);

        Assert.Equal(Organization, tenant.OrganizationId);
    }

    [Fact]
    public void ReadingItUnset_Throws()
    {
        var tenant = new WorkerTenantContext();

        // Returning Guid.Empty instead would quietly match no rows and look like an
        // empty database rather than a missing tenant.
        var exception = Assert.Throws<InvalidOperationException>(() => tenant.OrganizationId);

        Assert.Contains("No tenant has been set", exception.Message);
    }

    [Fact]
    public void SettingItTwice_Throws()
    {
        var tenant = new WorkerTenantContext();
        tenant.SetOrganization(Organization);

        // The scope may already hold a database context bound to the first tenant, so
        // re-pointing it is the one way a run could write into the wrong organization.
        var exception = Assert.Throws<InvalidOperationException>(
            () => tenant.SetOrganization(Guid.NewGuid()));

        Assert.Contains("already bound", exception.Message);
    }

    [Fact]
    public void SettingTheSameTenantTwice_AlsoThrows()
    {
        var tenant = new WorkerTenantContext();
        tenant.SetOrganization(Organization);

        // Deliberately strict: a second call means a scope is being reused, which is
        // the thing being prevented, whatever value it carries.
        Assert.Throws<InvalidOperationException>(() => tenant.SetOrganization(Organization));
    }

    [Fact]
    public void AnEmptyOrganizationId_IsRejected()
    {
        var tenant = new WorkerTenantContext();

        Assert.Throws<ArgumentException>(() => tenant.SetOrganization(Guid.Empty));
    }
}
