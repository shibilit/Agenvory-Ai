using System.Security.Claims;
using System.Text;
using Agenvory.Application.Auth;
using Agenvory.Application.Interfaces;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Agenvory.Infrastructure.Identity;

/// <summary>
/// Signs access tokens as JWTs.
/// </summary>
/// <remarks>
/// The claim names here are the contract between this and
/// <c>HttpTenantContext</c> / the API's authorization, so they live as constants rather
/// than string literals at both ends — a typo in one place would not fail to compile,
/// it would silently produce a token nobody can read the organization out of.
/// </remarks>
public sealed class JwtAccessTokenIssuer : IAccessTokenIssuer
{
    /// <summary>The organization this token is scoped to.</summary>
    public const string OrganizationClaim = "org";

    public const string OrganizationNameClaim = "org_name";

    /// <summary>
    /// The caller's role in that organization. Emitted as the standard role claim type
    /// so <c>[Authorize(Roles = ...)]</c> and role policies work without a custom
    /// handler.
    /// </summary>
    public const string RoleClaim = ClaimTypes.Role;

    private readonly AuthOptions _options;
    private readonly SigningCredentials _credentials;

    public JwtAccessTokenIssuer(IOptions<AuthOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options.Value;

        _credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SigningKey)),
            SecurityAlgorithms.HmacSha256);
    }

    public IssuedAccessToken Issue(AuthenticatedUser user)
    {
        ArgumentNullException.ThrowIfNull(user);

        var issuedAt = DateTimeOffset.UtcNow;
        var expiresAt = issuedAt.AddMinutes(_options.AccessTokenMinutes);

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            IssuedAt = issuedAt.UtcDateTime,
            NotBefore = issuedAt.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            SigningCredentials = _credentials,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.UserId.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, user.Email),
                new Claim(OrganizationClaim, user.OrganizationId.ToString()),
                new Claim(OrganizationNameClaim, user.OrganizationName),
                new Claim(RoleClaim, user.Role.ToString()),
                // A distinct id per token, so one can be identified in a log without
                // the log holding the token itself.
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            ]),
        };

        return new IssuedAccessToken(
            new JsonWebTokenHandler().CreateToken(descriptor), expiresAt);
    }
}
