using System.Security.Claims;
using Agenvory.Application.Interfaces;
using Agenvory.Infrastructure.Identity;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Agenvory.API.Auth;

/// <summary>
/// Resolves the organization from the caller's validated access token.
/// </summary>
/// <remarks>
/// <para>
/// This is what makes every query filter in the system tenant-correct, so the one thing
/// it must never do is guess. There is no fallback organization and no default: a
/// request that reaches a tenant-scoped query without a readable <c>org</c> claim is a
/// bug in the authorization wiring, and it throws rather than quietly serving somebody
/// else's rows.
/// </para>
/// <para>
/// Read lazily rather than in the constructor. The context is scoped and gets
/// constructed for anonymous requests too — the login endpoint resolves a database
/// context, which needs this — and those have no organization yet. Throwing at
/// construction would make signing in impossible.
/// </para>
/// </remarks>
public sealed class HttpTenantContext : ITenantContext
{
    private readonly IHttpContextAccessor _accessor;

    public HttpTenantContext(IHttpContextAccessor accessor) => _accessor = accessor;

    public Guid OrganizationId
    {
        get
        {
            var user = _accessor.HttpContext?.User;

            if (user?.Identity?.IsAuthenticated != true)
            {
                throw new InvalidOperationException(
                    "No authenticated caller, so there is no organization to scope this " +
                    "query to. An endpoint that reads tenant-owned data must require " +
                    "authentication.");
            }

            var claim = user.FindFirstValue(JwtAccessTokenIssuer.OrganizationClaim);

            if (!Guid.TryParse(claim, out var organizationId))
            {
                throw new InvalidOperationException(
                    $"The access token carries no readable '{JwtAccessTokenIssuer.OrganizationClaim}' " +
                    "claim. Every token this system issues has one.");
            }

            return organizationId;
        }
    }
}

/// <summary>
/// Reads the caller's identity out of their claims.
/// </summary>
/// <remarks>
/// Extension methods rather than another injected service: these are pure reads of a
/// principal the framework already validated, and the claim names belong with the
/// issuer that wrote them.
/// </remarks>
public static class ClaimsPrincipalExtensions
{
    public static Guid? UserId(this ClaimsPrincipal principal)
    {
        var value = principal.FindFirstValue(JwtRegisteredClaimNames.Sub)
            // ASP.NET Core maps `sub` to NameIdentifier unless that mapping is turned
            // off. Both are checked so this does not depend on that setting.
            ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);

        return Guid.TryParse(value, out var id) ? id : null;
    }

    public static Guid? OrganizationId(this ClaimsPrincipal principal) =>
        Guid.TryParse(
            principal.FindFirstValue(JwtAccessTokenIssuer.OrganizationClaim), out var id)
            ? id
            : null;

    public static string? Email(this ClaimsPrincipal principal) =>
        principal.FindFirstValue(JwtRegisteredClaimNames.Email)
        ?? principal.FindFirstValue(ClaimTypes.Email);

    public static string? OrganizationName(this ClaimsPrincipal principal) =>
        principal.FindFirstValue(JwtAccessTokenIssuer.OrganizationNameClaim);

    public static string? Role(this ClaimsPrincipal principal) =>
        principal.FindFirstValue(ClaimTypes.Role);
}
