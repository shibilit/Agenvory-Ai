using System.Collections.Concurrent;
using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;

namespace Agenvory.IntegrationTests.Fakes;

/// <summary>
/// An in-memory user directory for the API tests.
/// </summary>
/// <remarks>
/// Storage only. The password hashing, the token signing, the JWT validation and the
/// authorization are all the real implementations — what is faked here is the table the
/// user came out of, consistent with the rest of this factory. The EF-backed directory
/// is covered against PostgreSQL in <c>Persistence/</c>.
/// </remarks>
public sealed class InMemoryUserDirectory : IUserDirectory
{
    private readonly ConcurrentDictionary<Guid, User> _users = new();
    private readonly ConcurrentDictionary<Guid, string> _organizations = new();
    private readonly List<OrganizationMember> _memberships = [];
    private readonly Lock _gate = new();

    private readonly IPasswordHasher _hasher;

    public InMemoryUserDirectory(IPasswordHasher hasher) => _hasher = hasher;

    public void Reset()
    {
        _users.Clear();
        _organizations.Clear();

        lock (_gate)
        {
            _memberships.Clear();
        }
    }

    /// <summary>Puts a user, an organization and a membership in place directly.</summary>
    public AuthenticatedUser Seed(
        string email,
        string password,
        Guid organizationId,
        string organizationName = "Test organization",
        OrganizationRole role = OrganizationRole.Owner,
        Guid? userId = null)
    {
        var user = new User
        {
            Id = userId ?? Guid.NewGuid(),
            Email = email.ToLowerInvariant(),
            FullName = "Test User",
            // Hashed by the real hasher, so a test that signs in exercises real
            // verification rather than a string comparison.
            PasswordHash = _hasher.Hash(password),
        };

        _users[user.Id] = user;
        _organizations[organizationId] = organizationName;

        lock (_gate)
        {
            _memberships.Add(new OrganizationMember
            {
                OrganizationId = organizationId,
                UserId = user.Id,
                Role = role,
            });
        }

        return new AuthenticatedUser(
            user.Id, user.Email, user.FullName, organizationId, organizationName, role);
    }

    public Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken) =>
        Task.FromResult(_users.Values.FirstOrDefault(u =>
            string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase)));

    public Task<User?> FindByIdAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(_users.TryGetValue(userId, out var user) ? user : null);

    public Task<AuthenticatedUser> RegisterAsync(
        string email,
        string passwordHash,
        string? fullName,
        string organizationName,
        CancellationToken cancellationToken)
    {
        var user = new User
        {
            Email = email.ToLowerInvariant(),
            FullName = fullName,
            PasswordHash = passwordHash,
        };

        var organizationId = Guid.NewGuid();

        _users[user.Id] = user;
        _organizations[organizationId] = organizationName;

        lock (_gate)
        {
            _memberships.Add(new OrganizationMember
            {
                OrganizationId = organizationId,
                UserId = user.Id,
                Role = OrganizationRole.Owner,
            });
        }

        return Task.FromResult(new AuthenticatedUser(
            user.Id, user.Email, user.FullName,
            organizationId, organizationName, OrganizationRole.Owner));
    }

    public Task<IReadOnlyList<Membership>> ListMembershipsAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<Membership>>(_memberships
                .Where(m => m.UserId == userId)
                .Select(m => new Membership(
                    m.OrganizationId,
                    _organizations.GetValueOrDefault(m.OrganizationId, "Unknown"),
                    m.Role))
                .ToList());
        }
    }

    public Task<Membership?> FindMembershipAsync(
        Guid userId,
        Guid organizationId,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var found = _memberships.FirstOrDefault(m =>
                m.UserId == userId && m.OrganizationId == organizationId);

            return Task.FromResult(found is null
                ? null
                : new Membership(
                    found.OrganizationId,
                    _organizations.GetValueOrDefault(found.OrganizationId, "Unknown"),
                    found.Role));
        }
    }

    /// <summary>Joins an existing user to another organization.</summary>
    public void AddMembership(
        Guid userId,
        Guid organizationId,
        string organizationName,
        OrganizationRole role = OrganizationRole.Member)
    {
        _organizations[organizationId] = organizationName;

        lock (_gate)
        {
            _memberships.Add(new OrganizationMember
            {
                OrganizationId = organizationId,
                UserId = userId,
                Role = role,
            });
        }
    }

    /// <summary>Removes a membership, so a test can revoke access mid-session.</summary>
    public void RemoveMembership(Guid userId, Guid organizationId)
    {
        lock (_gate)
        {
            _memberships.RemoveAll(m =>
                m.UserId == userId && m.OrganizationId == organizationId);
        }
    }

    public Task UpdatePasswordHashAsync(
        Guid userId,
        string hash,
        CancellationToken cancellationToken)
    {
        if (_users.TryGetValue(userId, out var user))
        {
            user.PasswordHash = hash;
        }

        return Task.CompletedTask;
    }
}

/// <summary>In-memory refresh tokens, with the same revocation semantics as the real store.</summary>
public sealed class InMemoryRefreshTokenStore : IRefreshTokenStore
{
    private readonly List<RefreshToken> _tokens = [];
    private readonly Lock _gate = new();

    public void Reset()
    {
        lock (_gate)
        {
            _tokens.Clear();
        }
    }

    public IReadOnlyList<RefreshToken> All
    {
        get
        {
            lock (_gate)
            {
                return _tokens.ToList();
            }
        }
    }

    public Task AddAsync(RefreshToken token, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _tokens.Add(token);
        }

        return Task.CompletedTask;
    }

    public Task<RefreshToken?> FindByHashAsync(
        string tokenHash,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_tokens.FirstOrDefault(t => t.TokenHash == tokenHash));
        }
    }

    public Task RevokeAsync(Guid tokenId, string reason, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            foreach (var token in _tokens.Where(t => t.Id == tokenId && t.RevokedAt is null))
            {
                token.RevokedAt = DateTimeOffset.UtcNow;
                token.RevokedReason = reason;
            }
        }

        return Task.CompletedTask;
    }

    public Task RevokeSessionAsync(
        Guid sessionId,
        string reason,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            foreach (var token in _tokens.Where(t =>
                         t.SessionId == sessionId && t.RevokedAt is null))
            {
                token.RevokedAt = DateTimeOffset.UtcNow;
                token.RevokedReason = reason;
            }
        }

        return Task.CompletedTask;
    }

    public Task RevokeAllForUserAsync(
        Guid userId,
        string reason,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            foreach (var token in _tokens.Where(t => t.UserId == userId && t.RevokedAt is null))
            {
                token.RevokedAt = DateTimeOffset.UtcNow;
                token.RevokedReason = reason;
            }
        }

        return Task.CompletedTask;
    }
}
