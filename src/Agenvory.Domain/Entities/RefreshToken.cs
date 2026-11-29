namespace Agenvory.Domain.Entities;

/// <summary>
/// A long-lived credential that buys short-lived access tokens.
/// </summary>
/// <remarks>
/// <para>
/// Access tokens are not revocable — that is the point of them, and why they expire in
/// minutes. This row is the thing that *is* revocable, so it is where sessions actually
/// live: deleting it ends a session, and nothing else can.
/// </para>
/// <para>
/// Only <see cref="TokenHash"/> is stored, never the token. A database leak then hands
/// over nothing usable, exactly as with a password.
/// </para>
/// </remarks>
public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Groups every token in one login's rotation chain.
    /// </summary>
    /// <remarks>
    /// Rotation means one stolen token is only useful until the legitimate client next
    /// refreshes. Detecting that — a token presented after it was already exchanged —
    /// means someone has a copy, and the only safe response is to end the whole chain
    /// rather than the one token. That requires knowing which tokens belong together.
    /// </remarks>
    public Guid SessionId { get; set; } = Guid.NewGuid();

    public Guid UserId { get; set; }

    public User? User { get; set; }

    /// <summary>
    /// The organization this session is scoped to. A user in several organizations gets
    /// one session per organization rather than a token that spans them.
    /// </summary>
    public Guid OrganizationId { get; set; }

    /// <summary>
    /// SHA-256 of the token.
    /// </summary>
    /// <remarks>
    /// A plain hash, not PBKDF2. Password hashing is slow on purpose because a password
    /// is low-entropy and guessable; this is 256 bits from a cryptographic RNG, so there
    /// is no dictionary to work through and the work factor would only slow down every
    /// legitimate refresh.
    /// </remarks>
    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Set when the token was exchanged or deliberately revoked.</summary>
    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>
    /// Why it was revoked, for the audit trail: rotated, signed out, or reuse detected.
    /// </summary>
    public string? RevokedReason { get; set; }

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;
}
