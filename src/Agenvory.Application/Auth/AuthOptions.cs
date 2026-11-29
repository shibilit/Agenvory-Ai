using System.ComponentModel.DataAnnotations;

namespace Agenvory.Application.Auth;

/// <summary>
/// Authentication settings. Bound from the <c>Auth</c> configuration section.
/// </summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>
    /// The HMAC key access tokens are signed with.
    /// </summary>
    /// <remarks>
    /// Has no default, and validation requires 32 characters: a signing key with a
    /// fallback value is a signing key that ships. Anyone holding it can mint a token
    /// for any user in any organization, so it belongs in the environment beside the
    /// Anthropic key and nowhere else.
    /// </remarks>
    [Required(AllowEmptyStrings = false, ErrorMessage = "Auth:SigningKey is required.")]
    [MinLength(32, ErrorMessage = "Auth:SigningKey must be at least 32 characters.")]
    public string SigningKey { get; set; } = string.Empty;

    [Required(AllowEmptyStrings = false)]
    public string Issuer { get; set; } = "agenvory";

    [Required(AllowEmptyStrings = false)]
    public string Audience { get; set; } = "agenvory-dashboard";

    /// <summary>
    /// How long an access token lasts.
    /// </summary>
    /// <remarks>
    /// Short, because an access token cannot be revoked — that is the trade a stateless
    /// token makes, and the expiry is the only bound on how long a stolen one works.
    /// Revoking a <i>session</i> is immediate; it just cannot reach a token already
    /// issued, so this is the window in which a removed user still gets through.
    /// </remarks>
    [Range(1, 1440)]
    public int AccessTokenMinutes { get; set; } = 15;

    /// <summary>How long a refresh token lasts if it is never used.</summary>
    [Range(1, 365)]
    public int RefreshTokenDays { get; set; } = 14;

    /// <summary>
    /// Whether anyone may create an account and an organization.
    /// </summary>
    /// <remarks>
    /// On, because this is the self-serve signup a SaaS product needs. Turn it off for a
    /// deployment where accounts are provisioned instead, and the endpoint disappears
    /// rather than becoming a way to create tenants in someone else's installation.
    /// </remarks>
    public bool AllowRegistration { get; set; } = true;

    /// <summary>Shortest password accepted at registration.</summary>
    [Range(8, 256)]
    public int MinimumPasswordLength { get; set; } = 12;
}
