using Agenvory.Application.Interfaces;
using Agenvory.Application.Memories;
using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure.Memories;
using Agenvory.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Agenvory.IntegrationTests.Persistence;

/// <summary>
/// Memory against a real PostgreSQL. The ranked search is a generated <c>tsvector</c>
/// column and a hand-written SQL query, so neither the ranking nor the tenant filter can
/// be verified anywhere but here.
/// </summary>
[Collection(PostgresCollection.Name)]
public class MemoryRecallTests : IAsyncLifetime
{
    private static readonly Guid OtherOrganizationId =
        Guid.Parse("00000000-0000-0000-0000-0000000000fd");

    private readonly PostgresFixture _postgres;

    public MemoryRecallTests(PostgresFixture postgres) => _postgres = postgres;

    public async Task InitializeAsync()
    {
        if (_postgres.Available)
        {
            await _postgres.ResetAsync();
            await _postgres.EnsureOrganizationAsync(OtherOrganizationId, "Another tenant");
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private PostgresMemoryService CreateService(
        AppDbContext context,
        Guid organizationId,
        MemoryOptions? options = null) =>
        new(
            context,
            new TestTenant(organizationId),
            Options.Create(options ?? new MemoryOptions()),
            NullLogger<PostgresMemoryService>.Instance);

    // ---- storing -----------------------------------------------------------------

    [SkippableFact]
    public async Task RememberAsync_StoresTheMemoryInTheCallersOrganization()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        var stored = await service.RememberAsync(
            new NewMemory(
                "The standard gross margin on hardware is 22%.",
                Category: "pricing"),
            default);

        var found = await service.FindAsync(stored.Id, default);

        Assert.NotNull(found);
        Assert.Equal("The standard gross margin on hardware is 22%.", found.Content);
        Assert.Equal("pricing", found.Category);
        Assert.Equal(MemorySource.Operator, found.Source);
    }

    [SkippableFact]
    public async Task RememberAsync_RefusesContentOverTheLimit()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(
            context,
            Organization.DefaultOrganizationId,
            new MemoryOptions { MaxContentCharacters = 100 });

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.RememberAsync(new NewMemory(new string('x', 101)), default));
    }

    [SkippableFact]
    public async Task RememberAsync_RefusesMetadataThatIsNotJson()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        // Caught before the insert, so the caller gets a readable message instead of a
        // Postgres jsonb error surfacing as a 500.
        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.RememberAsync(
                new NewMemory("A fact.", Metadata: "{not json"), default));

        Assert.Contains("valid JSON", error.Message);
    }

    [SkippableFact]
    public async Task RememberAsync_AcceptsJsonMetadataAndReadsItBack()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        var stored = await service.RememberAsync(
            new NewMemory("A fact.", Metadata: """{"confidence":"high"}"""), default);

        var found = await service.FindAsync(stored.Id, default);

        Assert.Contains("confidence", found!.Metadata);
    }

    // ---- ranked search -----------------------------------------------------------

    [SkippableFact]
    public async Task RecallAsync_RanksTheBetterMatchFirst()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        await service.RememberAsync(
            new NewMemory("Our office coffee machine is due for a service."), default);
        await service.RememberAsync(
            new NewMemory(
                "Gym management software pricing in Kochi starts around 8000 rupees a month."),
            default);

        var matches = await service.RecallAsync(
            new MemoryQuery("gym software pricing in Kochi"), default);

        Assert.NotEmpty(matches);
        Assert.Contains("Gym management software pricing", matches[0].Memory.Content);
        Assert.True(matches[0].Rank > 0d);
    }

    [SkippableFact]
    public async Task RecallAsync_MatchesOnAnyTermRatherThanRequiringAllOfThem()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        await service.RememberAsync(new NewMemory("Preferred suppliers must be EU-based."), default);

        // A run's recall query is the user's whole request, which is long. Every
        // *_to_tsquery function ANDs its terms, so without the rewrite to OR this
        // would demand a memory containing all of these words and return nothing.
        var matches = await service.RecallAsync(
            new MemoryQuery(
                "Compare gym management platforms and write a strategy report covering " +
                "suppliers, pricing and rollout timelines for the next fiscal year"),
            default);

        Assert.Contains("EU-based", Assert.Single(matches).Memory.Content);
    }

    [SkippableFact]
    public async Task RecallAsync_MatchesInflectedWords()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        await service.RememberAsync(
            new NewMemory("We negotiated renewal discounts with three vendors."), default);

        // Full-text search, not LIKE: "negotiating" and "negotiated" share a stem.
        var matches = await service.RecallAsync(
            new MemoryQuery("negotiating vendor discount"), default);

        Assert.Single(matches);
    }

    [SkippableFact]
    public async Task RecallAsync_SearchesTheCategoryAsWellAsTheContent()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        await service.RememberAsync(
            new NewMemory("Keep the headline figure under 50k.", Category: "budget"), default);

        var matches = await service.RecallAsync(new MemoryQuery("budget"), default);

        Assert.Single(matches);
    }

    [SkippableFact]
    public async Task RecallAsync_ReturnsNothingWhenTermsMatchNothing()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        await service.RememberAsync(new NewMemory("The margin is 22%."), default);

        // A real query that matches nothing returns nothing. Falling back to recent
        // memories here would feed a prompt facts with no bearing on it.
        var matches = await service.RecallAsync(
            new MemoryQuery("submarine propulsion metallurgy"), default);

        Assert.Empty(matches);
    }

    [SkippableFact]
    public async Task RecallAsync_WithNoSearchTerms_ReturnsTheMostRecent()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        await service.RememberAsync(new NewMemory("First fact."), default);
        await service.RememberAsync(new NewMemory("Second fact."), default);

        var matches = await service.RecallAsync(new MemoryQuery(string.Empty), default);

        Assert.Equal(2, matches.Count);
        // Rank 0 throughout: nothing was scored, and reporting a relevance figure for a
        // query with no terms would make the number meaningless elsewhere.
        Assert.All(matches, m => Assert.Equal(0d, m.Rank));
    }

    [SkippableFact]
    public async Task RecallAsync_SurvivesPunctuationAndOperatorsInTheQuery()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        await service.RememberAsync(new NewMemory("Pricing is per seat."), default);

        // The query text comes from a user request or a model, so it will eventually
        // contain the characters that make to_tsquery throw. websearch_to_tsquery does
        // not, which is why the query uses it.
        foreach (var text in new[]
                 {
                     "pricing & seats",
                     "pricing | seats",
                     "\"pricing",
                     "pricing:*",
                     "!!! pricing ???",
                     "-pricing",
                     "pricing <-> seat",
                 })
        {
            var matches = await service.RecallAsync(new MemoryQuery(text), default);
            Assert.True(matches.Count <= 1, text);
        }
    }

    [SkippableFact]
    public async Task RecallAsync_RestrictsToACategoryWhenOneIsGiven()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        await service.RememberAsync(
            new NewMemory("Vendor pricing is per seat.", Category: "pricing"), default);
        await service.RememberAsync(
            new NewMemory("Vendor pricing talks start in June.", Category: "timeline"), default);

        var matches = await service.RecallAsync(
            new MemoryQuery("vendor pricing", Category: "timeline"), default);

        Assert.Equal("timeline", Assert.Single(matches).Memory.Category);
    }

    // ---- bounds ------------------------------------------------------------------

    [SkippableFact]
    public async Task RecallAsync_NeverReturnsMoreThanMaxRecallResults()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(
            context,
            Organization.DefaultOrganizationId,
            new MemoryOptions { MaxRecallResults = 2 });

        for (var i = 0; i < 5; i++)
        {
            await service.RememberAsync(new NewMemory($"Vendor pricing note {i}."), default);
        }

        // Asked for more than the ceiling: the ceiling wins. Otherwise a tool call could
        // raise its own limit, and the bound would be advisory.
        var matches = await service.RecallAsync(
            new MemoryQuery("vendor pricing", Limit: 50), default);

        Assert.Equal(2, matches.Count);
    }

    [SkippableFact]
    public async Task RecallAsync_StopsAtTheCharacterBudgetAndDropsWholeMemories()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(
            context,
            Organization.DefaultOrganizationId,
            new MemoryOptions { MaxRecallCharacters = 500 });

        for (var i = 0; i < 5; i++)
        {
            await service.RememberAsync(
                new NewMemory($"Vendor pricing note {i}. " + new string('x', 300)), default);
        }

        var matches = await service.RecallAsync(new MemoryQuery("vendor pricing"), default);

        Assert.InRange(matches.Count, 1, 2);
        // Whole memories, never a truncated one: half a fact is worse than one fewer.
        Assert.All(matches, m => Assert.True(m.Memory.Content.Length > 300));
    }

    [SkippableFact]
    public async Task RecallAsync_ReturnsNothingWhenMemoryIsDisabled()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(
            context,
            Organization.DefaultOrganizationId,
            new MemoryOptions { Enabled = false });

        await service.RememberAsync(new NewMemory("The margin is 22%."), default);

        Assert.Empty(await service.RecallAsync(new MemoryQuery("margin"), default));

        // Recall is gated, listing is not: an operator can still read and curate what
        // is stored while memory is switched off.
        Assert.Single(await service.ListAsync(null, 50, false, default));
    }

    // ---- expiry ------------------------------------------------------------------

    [SkippableFact]
    public async Task RecallAsync_SkipsExpiredMemories()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        await service.RememberAsync(
            new NewMemory(
                "The launch discount is 30%.",
                ExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-1)),
            default);

        Assert.Empty(await service.RecallAsync(new MemoryQuery("launch discount"), default));
    }

    [SkippableFact]
    public async Task AnExpiredMemory_IsStillReadableForAudit()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        var stored = await service.RememberAsync(
            new NewMemory("Old price list.", ExpiresAt: DateTimeOffset.UtcNow.AddDays(-1)),
            default);

        // Expiry is applied when reading, not by deleting the row: you can still see
        // what an agent was told last month.
        Assert.Empty(await service.ListAsync(null, 50, includeExpired: false, default));
        Assert.Single(await service.ListAsync(null, 50, includeExpired: true, default));
        Assert.NotNull(await service.FindAsync(stored.Id, default));
        Assert.True(
            (await service.FindAsync(stored.Id, default))!.IsExpired(DateTimeOffset.UtcNow));
    }

    [SkippableFact]
    public async Task AMemoryWithNoExpiry_IsRecalledIndefinitely()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        await service.RememberAsync(new NewMemory("The fiscal year ends in March."), default);

        Assert.Single(await service.RecallAsync(new MemoryQuery("fiscal year"), default));
    }

    // ---- tenant isolation --------------------------------------------------------

    [SkippableFact]
    public async Task RecallAsync_NeverReturnsAnotherOrganizationsMemories()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var theirs = _postgres.CreateContext(OtherOrganizationId);
        await CreateService(theirs, OtherOrganizationId).RememberAsync(
            new NewMemory("Their gross margin is 44%."), default);

        await using var ours = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(ours, Organization.DefaultOrganizationId);

        // The ranked search is raw SQL, so the global query filter does not apply to it.
        // Its WHERE organization_id clause is the only thing keeping one tenant's
        // memories out of another's prompts, which makes this the most important
        // assertion in the file.
        Assert.Empty(await service.RecallAsync(new MemoryQuery("gross margin"), default));
        Assert.Empty(await service.RecallAsync(new MemoryQuery(string.Empty), default));
        Assert.Empty(await service.ListAsync(null, 50, true, default));
    }

    [SkippableFact]
    public async Task FindAsync_DoesNotReachAnotherOrganizationsMemory()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var theirs = _postgres.CreateContext(OtherOrganizationId);
        var stored = await CreateService(theirs, OtherOrganizationId).RememberAsync(
            new NewMemory("Their internal note."), default);

        await using var ours = _postgres.CreateContext(Organization.DefaultOrganizationId);

        Assert.Null(await CreateService(ours, Organization.DefaultOrganizationId)
            .FindAsync(stored.Id, default));
    }

    [SkippableFact]
    public async Task ForgetAsync_CannotDeleteAnotherOrganizationsMemory()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var theirs = _postgres.CreateContext(OtherOrganizationId);
        var theirService = CreateService(theirs, OtherOrganizationId);
        var stored = await theirService.RememberAsync(new NewMemory("Their note."), default);

        await using var ours = _postgres.CreateContext(Organization.DefaultOrganizationId);

        Assert.False(await CreateService(ours, Organization.DefaultOrganizationId)
            .ForgetAsync(stored.Id, default));

        // Still there, for its owner.
        Assert.NotNull(await theirService.FindAsync(stored.Id, default));
    }

    // ---- deleting ----------------------------------------------------------------

    [SkippableFact]
    public async Task ForgetAsync_RemovesTheMemory()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        var stored = await service.RememberAsync(
            new NewMemory("Something recorded in error."), default);

        Assert.True(await service.ForgetAsync(stored.Id, default));
        Assert.Null(await service.FindAsync(stored.Id, default));
    }

    [SkippableFact]
    public async Task ForgetAsync_ReportsAMissForAnUnknownId()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);

        Assert.False(await CreateService(context, Organization.DefaultOrganizationId)
            .ForgetAsync(Guid.NewGuid(), default));
    }

    // ---- provenance --------------------------------------------------------------

    [SkippableFact]
    public async Task AnAgentWrittenMemory_KeepsItsSourceAndRunThroughTheSearch()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = Guid.NewGuid();

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = CreateService(context, Organization.DefaultOrganizationId);

        await service.RememberAsync(
            new NewMemory(
                "Acme appears to lead the Kochi market.",
                Source: MemorySource.Agent,
                CreatedByRunId: runId),
            default);

        // Provenance has to survive the raw-SQL read path too: the search is where a
        // memory reaches a prompt, and that is the one place the label matters.
        var match = Assert.Single(
            await service.RecallAsync(new MemoryQuery("Acme Kochi market"), default));

        Assert.Equal(MemorySource.Agent, match.Memory.Source);
        Assert.Equal(runId, match.Memory.CreatedByRunId);
    }

    private sealed class TestTenant(Guid organizationId) : ITenantContext
    {
        public Guid OrganizationId { get; } = organizationId;
    }
}
