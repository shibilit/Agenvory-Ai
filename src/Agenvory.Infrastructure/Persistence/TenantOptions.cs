using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Microsoft.Extensions.Options;

namespace Agenvory.Infrastructure.Persistence;

/// <summary>
/// Which organization requests belong to until authentication exists.
/// </summary>
public sealed class TenantOptions
{
    public const string SectionName = "Tenant";

    /// <summary>
    /// Defaults to the organization the initial migration seeds.
    /// </summary>
    public Guid DefaultOrganizationId { get; set; } = Organization.DefaultOrganizationId;
}

/// <summary>
/// Resolves the tenant from configuration.
/// </summary>
/// <remarks>
/// A placeholder with a real purpose: it makes the query filters live and exercised from
/// Milestone 5 rather than switched on at the end. Milestone 11 replaces this with an
/// implementation that reads the organization from the caller's validated token, and
/// nothing else has to change — the filters already go through this interface.
/// </remarks>
public sealed class ConfiguredTenantContext : ITenantContext
{
    public ConfiguredTenantContext(IOptions<TenantOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        OrganizationId = options.Value.DefaultOrganizationId;
    }

    public Guid OrganizationId { get; }
}
