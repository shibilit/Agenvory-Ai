using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;

namespace Agenvory.Application.Interfaces;

/// <summary>
/// Hashes and verifies passwords. Implemented in Infrastructure over a real,
/// well-reviewed algorithm — never anything written here.
/// </summary>
public interface IPasswordHasher
{
    string Hash(string password);

    PasswordVerification Verify(string hash, string password);
}

/// <param name="NeedsRehash">
/// The password was right, but the stored hash uses older parameters. Raising the work
/// factor over time is only useful if existing hashes are upgraded, and the one moment
/// the plaintext is available to do that is a successful sign-in.
/// </param>
public enum PasswordVerification
{
    Failed = 0,
    Succeeded = 1,
    NeedsRehash = 2,
}

/// <summary>
/// Signs access tokens. The only thing in the system that mints a credential.
/// </summary>
public interface IAccessTokenIssuer
{
    IssuedAccessToken Issue(AuthenticatedUser user);
}

public sealed record IssuedAccessToken(string Token, DateTimeOffset ExpiresAt);

/// <summary>
/// Who the caller is, for one organization.
/// </summary>
/// <remarks>
/// <see cref="OrganizationId"/> is part of the identity, not a parameter alongside it.
/// A token that named a user without an organization would force every endpoint to work
/// out which tenant it meant, and the first one that got it wrong would read another
/// organization's data.
/// </remarks>
public sealed record AuthenticatedUser(
    Guid UserId,
    string Email,
    string? FullName,
    Guid OrganizationId,
    string OrganizationName,
    OrganizationRole Role
);

/// <summary>
/// Users, their organizations and their memberships.
/// </summary>
/// <remarks>
/// Not tenant-scoped, and it cannot be: finding out which organizations someone belongs
/// to is the step that happens *before* there is a tenant to scope to. Every method here
/// is therefore written to be reachable only from the authentication flow.
/// </remarks>
public interface IUserDirectory
{
    Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken);

    Task<User?> FindByIdAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a user, a new organization, and an Owner membership joining them.
    /// </summary>
    /// <param name="passwordHash">
    /// Already hashed. A plaintext password never reaches a store — hashing is the
    /// authentication service's job, and a directory that accepted one could write it
    /// to a column by mistake.
    /// </param>
    Task<AuthenticatedUser> RegisterAsync(
        string email,
        string passwordHash,
        string? fullName,
        string organizationName,
        CancellationToken cancellationToken);

    /// <summary>Every organization this user belongs to.</summary>
    Task<IReadOnlyList<Membership>> ListMembershipsAsync(
        Guid userId,
        CancellationToken cancellationToken);

    /// <summary>
    /// The membership joining this user to this organization, or null if there is none.
    /// </summary>
    /// <remarks>
    /// The check that stops a user asking for a token scoped to an organization they are
    /// not in. Called on every login and every refresh, never cached — a revoked
    /// membership has to take effect without waiting for a token to expire.
    /// </remarks>
    Task<Membership?> FindMembershipAsync(
        Guid userId,
        Guid organizationId,
        CancellationToken cancellationToken);

    /// <summary>Replaces a stored password hash, after a sign-in proved the password.</summary>
    Task UpdatePasswordHashAsync(Guid userId, string hash, CancellationToken cancellationToken);
}

public sealed record Membership(
    Guid OrganizationId,
    string OrganizationName,
    OrganizationRole Role
);

/// <summary>
/// Stores refresh tokens by hash, and nothing else about them.
/// </summary>
public interface IRefreshTokenStore
{
    Task AddAsync(RefreshToken token, CancellationToken cancellationToken);

    Task<RefreshToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken);

    Task RevokeAsync(Guid tokenId, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Revokes every token in one rotation chain.
    /// </summary>
    /// <remarks>
    /// The response to a token being presented twice. One of the two holders is an
    /// attacker and there is no way to tell which, so both lose the session.
    /// </remarks>
    Task RevokeSessionAsync(Guid sessionId, string reason, CancellationToken cancellationToken);

    /// <summary>Revokes every active session a user holds, across all organizations.</summary>
    Task RevokeAllForUserAsync(Guid userId, string reason, CancellationToken cancellationToken);
}
