using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure.Identity;
using Agenvory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Agenvory.IntegrationTests.Persistence;

/// <summary>
/// The real identity stores against a real PostgreSQL.
/// </summary>
/// <remarks>
/// The API tests fake the storage, so this is the only coverage of the EF queries — and
/// those queries deliberately call <c>IgnoreQueryFilters</c>, which is exactly the kind
/// of thing that has to be verified rather than reasoned about.
/// </remarks>
[Collection(PostgresCollection.Name)]
public class IdentityStoreTests : IAsyncLifetime
{
    private readonly PostgresFixture _postgres;

    public IdentityStoreTests(PostgresFixture postgres) => _postgres = postgres;

    public async Task InitializeAsync()
    {
        if (_postgres.Available)
        {
            await _postgres.ResetAsync();
            await ClearIdentityAsync();
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>
    /// Removes users, their sessions and every organization but the seeded default.
    /// </summary>
    /// <remarks>
    /// The shared fixture's reset leaves <c>organizations</c> alone so the seeded row
    /// survives, and never touched <c>users</c> at all. These tests create both, so
    /// they clean up after themselves rather than widening the shared reset and
    /// changing what every other test in the collection starts from.
    /// </remarks>
    private async Task ClearIdentityAsync()
    {
        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);

        await context.Database.ExecuteSqlRawAsync(
            """
            TRUNCATE TABLE refresh_tokens, organization_members, users RESTART IDENTITY CASCADE;
            DELETE FROM organizations WHERE id <> '00000000-0000-0000-0000-000000000001';
            """);
    }

    private static EfUserDirectory Directory(AppDbContext context) => new(context);

    private static EfRefreshTokenStore Tokens(AppDbContext context) => new(context);

    private AppDbContext Context() =>
        _postgres.CreateContext(Organization.DefaultOrganizationId);

    // ---- the directory -------------------------------------------------------------

    [SkippableFact]
    public async Task RegisterAsync_CreatesAUserAnOrganizationAndAnOwnerMembership()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = Context();
        var directory = Directory(context);

        var user = await directory.RegisterAsync(
            "founder@example.test", "a-hash", "A Founder", "Newly Founded Ltd", default);

        Assert.Equal("founder@example.test", user.Email);
        Assert.Equal("Newly Founded Ltd", user.OrganizationName);
        Assert.Equal(OrganizationRole.Owner, user.Role);

        var membership = await directory.FindMembershipAsync(
            user.UserId, user.OrganizationId, default);

        Assert.NotNull(membership);
        Assert.Equal(OrganizationRole.Owner, membership.Role);
    }

    [SkippableFact]
    public async Task FindByEmailAsync_FindsAUserCreatedInAnotherContext()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using (var writing = Context())
        {
            await Directory(writing).RegisterAsync(
                "someone@example.test", "a-hash", null, "Their Org", default);
        }

        // A fresh context, as the next request would have: proves the row landed rather
        // than only existing in a change tracker.
        await using var reading = Context();

        var found = await Directory(reading).FindByEmailAsync("someone@example.test", default);

        Assert.NotNull(found);
        Assert.Equal("a-hash", found.PasswordHash);
    }

    [SkippableFact]
    public async Task ListMembershipsAsync_SeesOrganizationsOutsideTheBoundTenant()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = Context();
        var directory = Directory(context);

        // Two organizations, neither of them the one this context is bound to.
        var first = await directory.RegisterAsync(
            "multi@example.test", "a-hash", null, "First Org", default);

        var second = new Organization { Name = "Second Org" };
        context.Organizations.Add(second);
        context.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationId = second.Id,
            UserId = first.UserId,
            Role = OrganizationRole.Member,
        });
        await context.SaveChangesAsync();

        var memberships = await directory.ListMembershipsAsync(first.UserId, default);

        // The query filter would have returned nothing here, because sign-in happens
        // before there is a tenant to filter by. This is why the directory ignores it —
        // and the assertion that the IgnoreQueryFilters call is actually doing its job.
        Assert.Equal(2, memberships.Count);
        Assert.Contains(memberships, m => m.OrganizationName == "First Org");
        Assert.Contains(memberships, m => m.OrganizationName == "Second Org");
    }

    [SkippableFact]
    public async Task FindMembershipAsync_ReturnsNullForAnOrganizationTheUserIsNotIn()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = Context();
        var directory = Directory(context);

        var user = await directory.RegisterAsync(
            "outsider@example.test", "a-hash", null, "Their Org", default);

        // The check that stops a caller asking for a token scoped to someone else's
        // tenant.
        Assert.Null(await directory.FindMembershipAsync(user.UserId, Guid.NewGuid(), default));
    }

    [SkippableFact]
    public async Task UpdatePasswordHashAsync_ReplacesTheStoredHash()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = Context();
        var directory = Directory(context);

        var user = await directory.RegisterAsync(
            "rehash@example.test", "old-hash", null, "Org", default);

        await directory.UpdatePasswordHashAsync(user.UserId, "new-hash", default);

        await using var reading = Context();
        var found = await Directory(reading).FindByIdAsync(user.UserId, default);

        Assert.Equal("new-hash", found!.PasswordHash);
    }

    // ---- refresh tokens ------------------------------------------------------------

    private static RefreshToken Token(Guid userId, Guid sessionId, string hash) => new()
    {
        SessionId = sessionId,
        UserId = userId,
        OrganizationId = Organization.DefaultOrganizationId,
        TokenHash = hash,
        ExpiresAt = DateTimeOffset.UtcNow.AddDays(14),
    };

    private async Task<Guid> CreateUserAsync(string email)
    {
        await using var context = Context();

        var user = await Directory(context).RegisterAsync(email, "a-hash", null, "Org", default);

        return user.UserId;
    }

    [SkippableFact]
    public async Task ARefreshToken_IsFoundByItsHash()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var userId = await CreateUserAsync("tokens@example.test");

        await using (var writing = Context())
        {
            await Tokens(writing).AddAsync(Token(userId, Guid.NewGuid(), "HASH-A"), default);
        }

        await using var reading = Context();
        var found = await Tokens(reading).FindByHashAsync("HASH-A", default);

        Assert.NotNull(found);
        Assert.Equal(userId, found.UserId);
        // Not tenant-filtered: a token is presented before a tenant is established, so
        // filtering would make every refresh return nothing.
        Assert.True(found.IsActive(DateTimeOffset.UtcNow));
    }

    [SkippableFact]
    public async Task RevokeSessionAsync_RevokesEveryTokenInTheChain()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var userId = await CreateUserAsync("session@example.test");
        var session = Guid.NewGuid();

        await using (var writing = Context())
        {
            var store = Tokens(writing);
            await store.AddAsync(Token(userId, session, "CHAIN-1"), default);
            await store.AddAsync(Token(userId, session, "CHAIN-2"), default);
            await store.AddAsync(Token(userId, Guid.NewGuid(), "OTHER"), default);
        }

        await using (var revoking = Context())
        {
            await Tokens(revoking).RevokeSessionAsync(session, "Reuse detected.", default);
        }

        await using var reading = Context();
        var store2 = Tokens(reading);

        Assert.NotNull((await store2.FindByHashAsync("CHAIN-1", default))!.RevokedAt);
        Assert.NotNull((await store2.FindByHashAsync("CHAIN-2", default))!.RevokedAt);
        // A different chain is untouched: reuse on one session is not a reason to sign
        // the user out of another device.
        Assert.Null((await store2.FindByHashAsync("OTHER", default))!.RevokedAt);
    }

    [SkippableFact]
    public async Task RevokeAllForUserAsync_EndsEverySessionTheUserHolds()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var userId = await CreateUserAsync("everywhere@example.test");
        var otherUserId = await CreateUserAsync("bystander@example.test");

        await using (var writing = Context())
        {
            var store = Tokens(writing);
            await store.AddAsync(Token(userId, Guid.NewGuid(), "MINE-1"), default);
            await store.AddAsync(Token(userId, Guid.NewGuid(), "MINE-2"), default);
            await store.AddAsync(Token(otherUserId, Guid.NewGuid(), "THEIRS"), default);
        }

        await using (var revoking = Context())
        {
            await Tokens(revoking).RevokeAllForUserAsync(userId, "Signed out.", default);
        }

        await using var reading = Context();
        var store2 = Tokens(reading);

        Assert.NotNull((await store2.FindByHashAsync("MINE-1", default))!.RevokedAt);
        Assert.NotNull((await store2.FindByHashAsync("MINE-2", default))!.RevokedAt);
        Assert.Null((await store2.FindByHashAsync("THEIRS", default))!.RevokedAt);
    }

    [SkippableFact]
    public async Task RevokeAsync_LeavesAnAlreadyRevokedTokensReasonAlone()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var userId = await CreateUserAsync("once@example.test");

        await using (var writing = Context())
        {
            await Tokens(writing).AddAsync(Token(userId, Guid.NewGuid(), "ONCE"), default);
        }

        await using var context = Context();
        var store = Tokens(context);
        var stored = await store.FindByHashAsync("ONCE", default);

        await store.RevokeAsync(stored!.Id, "Rotated.", default);
        await store.RevokeAsync(stored.Id, "Signed out.", default);

        // The first reason is the true one. Overwriting it would lose why a session
        // actually ended, which is the only thing the audit trail is for.
        var after = await store.FindByHashAsync("ONCE", default);
        Assert.Equal("Rotated.", after!.RevokedReason);
    }

    [SkippableFact]
    public async Task DeletingAnOrganization_TakesItsTenantOwnedDataWithIt()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = Context();

        var organization = new Organization { Name = "Doomed Org" };
        context.Organizations.Add(organization);
        context.Memories.Add(new Memory
        {
            OrganizationId = organization.Id,
            Content = "A memory that should not outlive its tenant.",
            Source = MemorySource.Operator,
        });
        await context.SaveChangesAsync();

        await context.Database.ExecuteSqlRawAsync(
            "DELETE FROM organizations WHERE id = {0}", organization.Id);

        // organization_id was a bare guid with no constraint until this was found by
        // deleting a verification account and watching its memory survive. The column
        // is denormalized onto every tenant-owned table for the sake of the query
        // filter and the indexes; that is a reason to skip the join, not a reason to
        // skip referential integrity.
        var orphans = await context.Memories
            .IgnoreQueryFilters()
            .CountAsync(m => m.OrganizationId == organization.Id);

        Assert.Equal(0, orphans);
    }

    [SkippableFact]
    public async Task DeletingAnOrganization_LeavesPlatformWideAgentsAlone()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = Context();

        var organization = new Organization { Name = "Doomed Org" };
        context.Organizations.Add(organization);
        context.Agents.Add(new Agent
        {
            OrganizationId = organization.Id,
            Name = "theirs",
            Role = "Theirs",
            SystemPrompt = "A tenant's own agent.",
        });
        context.Agents.Add(new Agent
        {
            // Null means platform-wide: visible to every tenant, owned by none.
            OrganizationId = null,
            Name = "platform",
            Role = "Platform",
            SystemPrompt = "Belongs to nobody in particular.",
        });
        await context.SaveChangesAsync();

        await context.Database.ExecuteSqlRawAsync(
            "DELETE FROM organizations WHERE id = {0}", organization.Id);

        var remaining = await context.Agents
            .IgnoreQueryFilters()
            .Select(a => a.Name)
            .ToListAsync();

        Assert.DoesNotContain("theirs", remaining);
        Assert.Contains("platform", remaining);
    }

    [SkippableFact]
    public async Task DeletingAUser_TakesTheirSessionsWithThem()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var userId = await CreateUserAsync("departing@example.test");

        await using (var writing = Context())
        {
            await Tokens(writing).AddAsync(Token(userId, Guid.NewGuid(), "DOOMED"), default);
        }

        await using (var deleting = Context())
        {
            await deleting.Database.ExecuteSqlRawAsync(
                "DELETE FROM users WHERE id = {0}", userId);
        }

        await using var reading = Context();

        // A refresh token outliving the account it authenticates would be a credential
        // for a user who no longer exists.
        Assert.Null(await Tokens(reading).FindByHashAsync("DOOMED", default));
    }
}
