using Agenvory.Application.Interfaces;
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
public sealed class AgenvoryApiFactory : WebApplicationFactory<Program>
{
    public FakeAIProvider Provider { get; } = new();

    public RecordingRunRepository Runs { get; } = new();

    public RecordingRunQueue Queue { get; } = new();

    public RecordingUsageTracker Usage { get; } = new();

    public StubUsageRepository UsageReports { get; } = new();

    public InMemoryMemoryService Memories { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Options validation runs at startup, so the host needs a syntactically present
        // key even though no real call is made.
        builder.UseSetting("Claude:ApiKey", "sk-ant-test-key-not-real");
        builder.UseSetting("Claude:Model", "claude-opus-5-5");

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
        });
    }

    public void ResetDoubles()
    {
        Provider.Reset();
        Runs.Reset();
        Queue.Reset();
        Usage.Reset();
        UsageReports.Reset();
        Memories.Reset();
    }
}
