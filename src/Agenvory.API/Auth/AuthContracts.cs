using System.ComponentModel.DataAnnotations;

namespace Agenvory.API.Auth;

public sealed class RegisterRequest
{
    [Required(AllowEmptyStrings = false, ErrorMessage = "email is required.")]
    [EmailAddress(ErrorMessage = "email must be an email address.")]
    [StringLength(255)]
    public string Email { get; set; } = string.Empty;

    /// <summary>
    /// The minimum is enforced by <c>Auth:MinimumPasswordLength</c>, not here, so one
    /// setting governs it. This only stops an absurd payload reaching the hasher.
    /// </summary>
    [Required(AllowEmptyStrings = false, ErrorMessage = "password is required.")]
    [StringLength(256, MinimumLength = 1)]
    public string Password { get; set; } = string.Empty;

    [StringLength(200)]
    public string? FullName { get; set; }

    [Required(AllowEmptyStrings = false, ErrorMessage = "organizationName is required.")]
    [StringLength(200, MinimumLength = 1)]
    public string OrganizationName { get; set; } = string.Empty;
}

public sealed class LoginRequest
{
    [Required(AllowEmptyStrings = false, ErrorMessage = "email is required.")]
    [StringLength(255)]
    public string Email { get; set; } = string.Empty;

    [Required(AllowEmptyStrings = false, ErrorMessage = "password is required.")]
    [StringLength(256)]
    public string Password { get; set; } = string.Empty;

    /// <summary>
    /// Which organization to sign in to. Optional when the account belongs to exactly
    /// one; required, as a second attempt, when it belongs to several.
    /// </summary>
    public Guid? OrganizationId { get; set; }
}

/// <summary>
/// Refreshing, and switching organization.
/// </summary>
/// <remarks>
/// The refresh token normally travels in an httpOnly cookie and is not in this body.
/// The field exists for a caller that cannot hold cookies — a script, or a test.
/// </remarks>
public sealed class RefreshRequest
{
    [StringLength(512)]
    public string? RefreshToken { get; set; }

    /// <summary>Switches to another organization the user belongs to.</summary>
    public Guid? OrganizationId { get; set; }
}

/// <param name="AccessToken">
/// Short-lived and not revocable. Hold it in memory; it is deliberately not returned in
/// a cookie, because the SignalR WebSocket handshake cannot set an Authorization header
/// and needs a token the client can pass itself.
/// </param>
/// <param name="RefreshToken">
/// Returned in the body only when the caller asked for it that way. A browser gets this
/// as an httpOnly cookie instead, where script cannot read it.
/// </param>
public sealed record AuthResponse(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    string? RefreshToken,
    AuthenticatedUserResponse User
);

public sealed record AuthenticatedUserResponse(
    Guid UserId,
    string Email,
    string? FullName,
    Guid OrganizationId,
    string OrganizationName,
    string Role
);

/// <summary>One organization the signed-in user belongs to.</summary>
public sealed record MembershipResponse(
    Guid OrganizationId,
    string OrganizationName,
    string Role
);
