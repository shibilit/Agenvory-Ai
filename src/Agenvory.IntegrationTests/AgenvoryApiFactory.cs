using Agenvory.Application.Interfaces;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Agenvory.Infrastructure.Identity;
using Agenvory.Domain.Entities;
using System.Net.Http.Headers;
using Agenvory.IntegrationTests.Fakes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Agenvory.IntegrationTests;

/// <summary>
/// Boots the real API host with the model call and the database swapped for in-memory
/// doubles, so these tests exercise the whole pipeline without spending money or
/// needing a running PostgreSQL. The real repository and usage tracker are covered
/// against PostgreSQL in <c>Persistence/</c>.
/// </summary>
public class AgenvoryApiFactory : WebApplicationFactory<Program>
{
    public FakeAIProvider Provider { get; } = new();

    public RecordingRunRepository Runs { get; } = new();

    public RecordingRunQueue Queue { get; } = new();

    public RecordingUsageTracker Usage { get; } = new();

    public StubUsageRepository UsageReports { get; } = new();

    public InMemoryMemoryService Memories { get; } = new();

    /// <summary>
    /// The signing key these tests' tokens are issued and validated with. A fixed
    /// value, because it has to be the same on both sides of the host boundary; it is
    /// not a secret and is not used anywhere real.
    /// </summary>
    public const string SigningKey = "integration-tests-signing-key-not-a-secret-00";

    public static readonly Guid TestOrganizationId = Organization.DefaultOrganizationId;

    public const string TestEmail = "operator@example.test";

    public const string TestPassword = "correct horse battery staple";

    /// <summary>
    /// The user directory these tests sign in against.
    /// </summary>
    /// <remarks>
    /// Built here rather than in <c>ConfigureWebHost</c>, which runs lazily on first
    /// use: a test constructor that calls <see cref="ResetDoubles"/> before creating a
    /// client would otherwise find this null.
    /// </remarks>
    public InMemoryUserDirectory Users { get; } = new(new IdentityPasswordHasher());

    public InMemoryRefreshTokenStore RefreshTokens { get; } = new();

    /// <summary>The seeded account every authenticated client is signed in as.</summary>
    public AuthenticatedUser SeededUser { get; private set; }

    public AgenvoryApiFactory() =>
        SeededUser = Users.Seed(TestEmail, TestPassword, TestOrganizationId);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Options validation runs at startup, so the host needs a syntactically present
        // key even though no real call is made.
        builder.UseSetting("Claude:ApiKey", "sk-ant-test-key-not-real");
        builder.UseSetting("Claude:Model", "claude-opus-5-5");

        // Auth options validate at startup and the signing key has no default, so the
        // host will not boot without these.
        builder.UseSetting("Auth:SigningKey", SigningKey);
        builder.UseSetting("Auth:Issuer", "agenvory-tests");
        builder.UseSetting("Auth:Audience", "agenvory-tests");

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IAIProvider>();
            services.AddSingleton<IAIProvider>(Provider);

            services.RemoveAll<IRunRepository>();
            services.AddSingleton<IRunRepository>(Runs);

            services.RemoveAll<IRunQueue>();
            services.AddSingleton<IRunQueue>(Queue);

            services.RemoveAll<IUsageTracker>();
            services.AddSingleton<IUsageTracker>(Usage);

            services.RemoveAll<IUsageRepository>();
            services.AddSingleton<IUsageRepository>(UsageReports);

            services.RemoveAll<IMemoryService>();
            services.AddSingleton<IMemoryService>(Memories);

            // Storage only. The hasher, the issuer, the JWT middleware and the
            // authorization policy are all real, so these tests exercise the whole
            // authentication path and fake only the table the user came from.
            services.RemoveAll<IUserDirectory>();
            services.AddSingleton<IUserDirectory>(Users);

            services.RemoveAll<IRefreshTokenStore>();
            services.AddSingleton<IRefreshTokenStore>(RefreshTokens);
        });
    }

    /// <summary>
    /// Every client is signed in as the seeded user, so the existing endpoint tests
    /// keep testing what they were written to test rather than all asserting 401.
    /// </summary>
    /// <remarks>
    /// The token is minted by the real <see cref="IAccessTokenIssuer"/> and validated
    /// by the real middleware — this is a genuine signed JWT, not a test
    /// authentication handler that waves requests through. Tests that need an
    /// anonymous caller use <see cref="CreateAnonymousClient"/>.
    /// </remarks>
    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);

        var token = Services.GetRequiredService<IAccessTokenIssuer>().Issue(SeededUser);

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token.Token);
    }

    /// <summary>A client with no credentials, for asserting that an endpoint refuses one.</summary>
    /// <remarks>
    /// The header is cleared afterwards because <c>CreateDefaultClient</c> runs
    /// <see cref="ConfigureClient"/> too — without this the "anonymous" client carries
    /// the seeded token and every 401 assertion silently tests nothing.
    /// </remarks>
    public HttpClient CreateAnonymousClient()
    {
        var client = CreateDefaultClient(new RedirectHandler());
        client.DefaultRequestHeaders.Authorization = null;

        return client;
    }

    /// <summary>A client signed in as someone else, for cross-tenant assertions.</summary>
    public HttpClient CreateClientFor(AuthenticatedUser user)
    {
        var client = CreateAnonymousClient();
        var token = Services.GetRequiredService<IAccessTokenIssuer>().Issue(user);

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token.Token);

        return client;
    }

    public void ResetDoubles()
    {
        Provider.Reset();
        Runs.Reset();
        Queue.Reset();
        Usage.Reset();
        UsageReports.Reset();
        Memories.Reset();
        RefreshTokens.Reset();
        Users.Reset();
        SeededUser = Users.Seed(TestEmail, TestPassword, TestOrganizationId);
    }
}
