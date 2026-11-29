using System.Security.Cryptography;
using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Agenvory.Application.Auth;

/// <summary>
/// Registering, signing in, refreshing and signing out.
/// </summary>
/// <remarks>
/// Returns <see cref="AuthResult"/> rather than throwing for an expected failure — a
/// wrong password is not exceptional, it is the normal case this exists to handle. Only
/// a misconfiguration throws.
/// </remarks>
public sealed class AuthenticationService
{
    /// <summary>
    /// Bytes of entropy in a refresh token. 256 bits: not guessable, and the reason the
    /// store can hash it with SHA-256 rather than a password algorithm.
    /// </summary>
    private const int RefreshTokenBytes = 32;

    private readonly IUserDirectory _users;
    private readonly IRefreshTokenStore _tokens;
    private readonly IPasswordHasher _passwords;
    private readonly IAccessTokenIssuer _issuer;
    private readonly AuthOptions _options;
    private readonly ILogger<AuthenticationService> _logger;

    public AuthenticationService(
        IUserDirectory users,
        IRefreshTokenStore tokens,
        IPasswordHasher passwords,
        IAccessTokenIssuer issuer,
        IOptions<AuthOptions> options,
        ILogger<AuthenticationService> logger)
    {
        _users = users;
        _tokens = tokens;
        _passwords = passwords;
        _issuer = issuer;
        _options = options.Value;
        _logger = logger;

        // A password nobody holds. Random, so it is not even theoretically a credential.
        _dummyHash = new Lazy<string>(() =>
            passwords.Hash(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))));
    }

    public async Task<AuthResult> RegisterAsync(
        string email,
        string password,
        string? fullName,
        string organizationName,
        CancellationToken cancellationToken)
    {
        if (!_options.AllowRegistration)
        {
            return AuthResult.Invalid("Registration is disabled in this deployment.");
        }

        var normalized = NormalizeEmail(email);

        if (password.Length < _options.MinimumPasswordLength)
        {
            return AuthResult.Invalid(
                $"The password must be at least {_options.MinimumPasswordLength} characters.",
                "password");
        }

        if (await _users.FindByEmailAsync(normalized, cancellationToken) is not null)
        {
            // Says plainly that the address is taken. The alternative -- a vague error to
            // avoid confirming the account exists -- does not work for a signup form:
            // anyone can learn the same thing by trying to register, and the vagueness
            // only lands on the legitimate person who forgot they had an account.
            return AuthResult.Invalid(
                "An account already exists for that email address.", "email");
        }

        var user = await _users.RegisterAsync(
            normalized,
            _passwords.Hash(password),
            fullName,
            organizationName,
            cancellationToken);

        _logger.LogInformation(
            "Registered user {UserId} and organization {OrganizationId}.",
            user.UserId, user.OrganizationId);

        return await IssueAsync(user, sessionId: Guid.NewGuid(), cancellationToken);
    }

    public async Task<AuthResult> LoginAsync(
        string email,
        string password,
        Guid? organizationId,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeEmail(email);
        var user = await _users.FindByEmailAsync(normalized, cancellationToken);

        if (user?.PasswordHash is null)
        {
            // Both branches -- no such user, and a user with no password set -- give the
            // same answer and take a comparable amount of work, because a faster "no such
            // user" is how an attacker enumerates addresses.
            _passwords.Verify(_dummyHash.Value, password);
            return AuthResult.Rejected(InvalidCredentials);
        }

        var verification = _passwords.Verify(user.PasswordHash, password);

        if (verification == PasswordVerification.Failed)
        {
            return AuthResult.Rejected(InvalidCredentials);
        }

        if (verification == PasswordVerification.NeedsRehash)
        {
            // The one moment the plaintext is available to upgrade the stored hash.
            await _users.UpdatePasswordHashAsync(
                user.Id, _passwords.Hash(password), cancellationToken);

            _logger.LogInformation("Upgraded the password hash for user {UserId}.", user.Id);
        }

        var memberships = await _users.ListMembershipsAsync(user.Id, cancellationToken);

        if (memberships.Count == 0)
        {
            // A real account with nothing to sign in to. Not a credentials problem, and
            // saying so is not a leak: they already proved who they are.
            return AuthResult.Rejected("This account does not belong to any organization.");
        }

        var chosen = organizationId is null
            ? memberships.Count == 1 ? memberships[0] : null
            : memberships.FirstOrDefault(m => m.OrganizationId == organizationId);

        if (chosen is null)
        {
            return organizationId is null
                ? AuthResult.ChoiceRequired(memberships)
                // Indistinguishable from an organization that does not exist, on purpose:
                // a different message would confirm which ids are real.
                : AuthResult.Rejected("You do not belong to that organization.");
        }

        return await IssueAsync(
            new AuthenticatedUser(
                user.Id, user.Email, user.FullName,
                chosen.OrganizationId, chosen.OrganizationName, chosen.Role),
            sessionId: Guid.NewGuid(),
            cancellationToken);
    }

    /// <summary>
    /// Exchanges a refresh token for a new pair, rotating it.
    /// </summary>
    /// <param name="organizationId">
    /// Switches the session to another of the user's organizations. The membership is
    /// re-checked, so this cannot be used to reach one they were removed from.
    /// </param>
    public async Task<AuthResult> RefreshAsync(
        string refreshToken,
        Guid? organizationId,
        CancellationToken cancellationToken)
    {
        var stored = await _tokens.FindByHashAsync(HashToken(refreshToken), cancellationToken);

        if (stored is null)
        {
            return AuthResult.Rejected(InvalidSession);
        }

        var now = DateTimeOffset.UtcNow;

        if (stored.RevokedAt is not null)
        {
            // Presented after it was already exchanged. Either an attacker has a copy or
            // the legitimate client is replaying an old one, and there is no way to tell
            // which -- so the whole chain goes, and both sides have to sign in again.
            _logger.LogWarning(
                "Refresh token reuse detected on session {SessionId}; revoking the session.",
                stored.SessionId);

            await _tokens.RevokeSessionAsync(
                stored.SessionId, "Reuse detected.", cancellationToken);

            return AuthResult.Rejected(InvalidSession);
        }

        if (!stored.IsActive(now))
        {
            return AuthResult.Rejected(InvalidSession);
        }

        var user = await _users.FindByIdAsync(stored.UserId, cancellationToken);

        if (user is null)
        {
            await _tokens.RevokeSessionAsync(
                stored.SessionId, "The user no longer exists.", cancellationToken);

            return AuthResult.Rejected(InvalidSession);
        }

        var targetOrganization = organizationId ?? stored.OrganizationId;

        // Re-read on every refresh rather than trusting the token's own claim. This is
        // what makes removing someone from an organization take effect within one access
        // token's lifetime instead of within a fortnight.
        var membership = await _users.FindMembershipAsync(
            user.Id, targetOrganization, cancellationToken);

        if (membership is null)
        {
            await _tokens.RevokeSessionAsync(
                stored.SessionId, "Membership was revoked.", cancellationToken);

            return AuthResult.Rejected(InvalidSession);
        }

        await _tokens.RevokeAsync(stored.Id, "Rotated.", cancellationToken);

        return await IssueAsync(
            new AuthenticatedUser(
                user.Id, user.Email, user.FullName,
                membership.OrganizationId, membership.OrganizationName, membership.Role),
            stored.SessionId,
            cancellationToken);
    }

    /// <summary>
    /// Ends the session a refresh token belongs to.
    /// </summary>
    /// <remarks>
    /// Deliberately silent about whether the token was real. Signing out is not a place
    /// to tell a caller whether they held a valid credential, and there is nothing
    /// useful for the client to do differently either way.
    /// </remarks>
    public async Task LogoutAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var stored = await _tokens.FindByHashAsync(HashToken(refreshToken), cancellationToken);

        if (stored is not null)
        {
            await _tokens.RevokeSessionAsync(
                stored.SessionId, "Signed out.", cancellationToken);
        }
    }

    public Task LogoutEverywhereAsync(Guid userId, CancellationToken cancellationToken) =>
        _tokens.RevokeAllForUserAsync(userId, "Signed out everywhere.", cancellationToken);

    private async Task<AuthResult> IssueAsync(
        AuthenticatedUser user,
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        var access = _issuer.Issue(user);
        var refresh = CreateRefreshToken();

        await _tokens.AddAsync(
            new RefreshToken
            {
                SessionId = sessionId,
                UserId = user.UserId,
                OrganizationId = user.OrganizationId,
                TokenHash = HashToken(refresh),
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(_options.RefreshTokenDays),
            },
            cancellationToken);

        return AuthResult.Succeeded(user, access, refresh);
    }

    private static string CreateRefreshToken() =>
        // URL-safe, because it travels in a cookie and sometimes a header.
        Base64Url(RandomNumberGenerator.GetBytes(RefreshTokenBytes));

    /// <summary>
    /// SHA-256 of a refresh token. See <see cref="RefreshToken.TokenHash"/> for why a
    /// password algorithm would be the wrong tool here.
    /// </summary>
    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Lower-cased and trimmed, so one address cannot become two accounts.</summary>
    private static string NormalizeEmail(string email) =>
        (email ?? string.Empty).Trim().ToLowerInvariant();

    private const string InvalidCredentials = "That email address and password do not match.";

    private const string InvalidSession = "Your session has expired. Sign in again.";

    /// <summary>
    /// A hash to verify against when no user was found, so a missing account costs the
    /// same work as a wrong password and the endpoint cannot be used to enumerate
    /// addresses.
    /// </summary>
    /// <remarks>
    /// Generated by the real hasher rather than hardcoded. A handwritten constant has
    /// to be a byte-exact, current-parameter hash or the verifier rejects it on sight
    /// and returns in microseconds — which is precisely the timing difference this
    /// exists to remove, except now invisible. Deriving it here makes it correct by
    /// construction, at the cost of one key derivation the first time an unknown
    /// address is tried.
    /// </remarks>
    private readonly Lazy<string> _dummyHash;
}

/// <summary>
/// What an authentication attempt produced.
/// </summary>
/// <summary>Why an attempt did not produce a session.</summary>
/// <remarks>
/// The distinction exists so the API can answer with the right status. "Your password
/// is wrong" and "that password is too short to register with" are not the same kind of
/// answer: one is a failed authentication, the other is a malformed request, and
/// returning 401 for both sends a signup form to a login page.
/// </remarks>
public enum AuthFailure
{
    None = 0,

    /// <summary>Wrong credentials, or none that match. 401.</summary>
    InvalidCredentials,

    /// <summary>The request itself was not acceptable. 400.</summary>
    Invalid,

    /// <summary>Credentials were fine; the caller must choose an organization. 400.</summary>
    ChoiceRequired,
}

/// <param name="Organizations">
/// Set only when the user belongs to several organizations and did not say which. The
/// caller picks one and signs in again.
/// </param>
public sealed record AuthResult(
    bool Success,
    AuthenticatedUser? User = null,
    IssuedAccessToken? AccessToken = null,
    string? RefreshToken = null,
    string? Error = null,
    AuthFailure Failure = AuthFailure.None,
    IReadOnlyList<Membership>? Organizations = null
)
{
    /// <summary>Which field an <see cref="AuthFailure.Invalid"/> result is about.</summary>
    public string Field { get; init; } = "request";

    public static AuthResult Succeeded(
        AuthenticatedUser user, IssuedAccessToken access, string refresh) =>
        new(true, user, access, refresh);

    /// <summary>Wrong or unusable credentials.</summary>
    public static AuthResult Rejected(string error) =>
        new(false, Error: error, Failure: AuthFailure.InvalidCredentials);

    /// <summary>A request that could not be accepted, whoever sent it.</summary>
    public static AuthResult Invalid(string error, string field = "request") =>
        new(false, Error: error, Failure: AuthFailure.Invalid) { Field = field };

    public static AuthResult ChoiceRequired(IReadOnlyList<Membership> organizations) =>
        new(
            false,
            Error: "This account belongs to several organizations. Choose one.",
            Failure: AuthFailure.ChoiceRequired,
            Organizations: organizations);
}
