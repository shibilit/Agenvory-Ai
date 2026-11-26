namespace Agenvory.Application.Interfaces;

/// <summary>
/// Which organization the current operation belongs to.
/// </summary>
/// <remarks>
/// Deliberately non-nullable. A nullable tenant would need a "no tenant yet" branch in
/// every query filter, and that branch is exactly how cross-tenant leaks happen — it
/// starts as a development convenience and survives into production. Until
/// authentication lands, the implementation resolves a configured organization, so the
/// filters are always on and always have a real value to compare against.
/// </remarks>
public interface ITenantContext
{
    Guid OrganizationId { get; }
}
