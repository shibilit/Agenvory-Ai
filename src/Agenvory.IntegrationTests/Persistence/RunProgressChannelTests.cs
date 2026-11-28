using Agenvory.Application.Interfaces;
using Agenvory.Infrastructure.Progress;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Agenvory.IntegrationTests.Persistence;

/// <summary>
/// Run progress over a real PostgreSQL <c>LISTEN</c>/<c>NOTIFY</c> round trip.
/// </summary>
/// <remarks>
/// The publisher and the listener are two processes in production, and nothing above
/// them can tell whether the channel actually carries a message. A unit test would only
/// prove that a sink was called. This proves the payload survives the database.
/// </remarks>
[Collection(PostgresCollection.Name)]
public class RunProgressChannelTests : IAsyncLifetime
{
    private readonly PostgresFixture _postgres;

    private NpgsqlDataSource? _dataSource;

    public RunProgressChannelTests(PostgresFixture postgres) => _postgres = postgres;

    public Task InitializeAsync()
    {
        if (_postgres.Available)
        {
            _dataSource = NpgsqlDataSource.Create(_postgres.ConnectionString!);
        }

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_dataSource is not null)
        {
            await _dataSource.DisposeAsync();
        }
    }

    /// <summary>
    /// Starts a listener, waits until it is actually listening, and returns it with the
    /// token source that stops it.
    /// </summary>
    /// <remarks>
    /// The wait matters: NOTIFY is not durable, so a message published before
    /// <c>LISTEN</c> has been executed is simply gone and the test would fail for a
    /// reason that has nothing to do with the code. Publishing in a loop until something
    /// arrives is what makes this reliable rather than timing-dependent.
    /// </remarks>
    private (PostgresRunProgressListener Listener, CancellationTokenSource Stop) StartListener()
    {
        var listener = new PostgresRunProgressListener(
            _dataSource!, NullLogger<PostgresRunProgressListener>.Instance);

        var stop = new CancellationTokenSource();
        _ = listener.ListenAsync(stop.Token);

        return (listener, stop);
    }

    private PostgresRunProgressPublisher CreatePublisher() =>
        new(_dataSource!, NullLogger<PostgresRunProgressPublisher>.Instance);

    /// <summary>
    /// Publishes until the reader yields something, so the test does not race the
    /// listener's startup.
    /// </summary>
    private static async Task<RunProgress> PublishUntilReceivedAsync(
        PostgresRunProgressPublisher publisher,
        IAsyncEnumerator<RunProgress> reader,
        RunProgress progress)
    {
        var received = reader.MoveNextAsync();

        for (var attempt = 0; attempt < 50 && !received.IsCompleted; attempt++)
        {
            await publisher.PublishAsync(progress, default);
            await Task.Delay(100);
        }

        Assert.True(await received, "Nothing arrived on the progress channel.");

        return reader.Current;
    }

    [SkippableFact]
    public async Task APublishedEvent_ArrivesAtTheListener()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var (listener, stop) = StartListener();
        await using var _ = listener;
        using var __ = stop;

        var reader = listener.ReadAllAsync(default).GetAsyncEnumerator();
        await using var ___ = reader;

        var runId = Guid.NewGuid();
        var sent = new RunProgress(
            runId,
            RunStage.TaskFinished,
            TaskId: "t1",
            Agent: "researcher",
            Status: "Completed",
            Detail: "Find vendors",
            CompletedTasks: 1,
            TotalTasks: 3,
            TotalTokens: 1234);

        var received = await PublishUntilReceivedAsync(CreatePublisher(), reader, sent);

        Assert.Equal(runId, received.RunId);
        // The stage travels as its name, so reordering the enum cannot reinterpret a
        // payload written by another build.
        Assert.Equal(RunStage.TaskFinished, received.Stage);
        Assert.Equal("t1", received.TaskId);
        Assert.Equal("researcher", received.Agent);
        Assert.Equal("Completed", received.Status);
        Assert.Equal("Find vendors", received.Detail);
        Assert.Equal(1, received.CompletedTasks);
        Assert.Equal(3, received.TotalTasks);
        Assert.Equal(1234, received.TotalTokens);
    }

    [SkippableFact]
    public async Task AnOversizedDetail_IsTruncatedRatherThanRejected()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var (listener, stop) = StartListener();
        await using var _ = listener;
        using var __ = stop;

        var reader = listener.ReadAllAsync(default).GetAsyncEnumerator();
        await using var ___ = reader;

        // PostgreSQL caps a NOTIFY payload at 8000 bytes and raises an error past it,
        // so an unbounded Detail would mean a failure reason long enough to break the
        // publish — and a failed publish is exactly when a watcher most needs the
        // message.
        var sent = new RunProgress(
            Guid.NewGuid(),
            RunStage.Finished,
            Status: "Failed",
            Detail: new string('x', 20_000));

        var received = await PublishUntilReceivedAsync(CreatePublisher(), reader, sent);

        Assert.NotNull(received.Detail);
        Assert.Equal(RunProgressChannel.MaxDetailCharacters + 1, received.Detail.Length);
        Assert.EndsWith("…", received.Detail, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task AnUnreadablePayload_DoesNotStopTheListener()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var (listener, stop) = StartListener();
        await using var _ = listener;
        using var __ = stop;

        var reader = listener.ReadAllAsync(default).GetAsyncEnumerator();
        await using var ___ = reader;

        var publisher = CreatePublisher();
        var good = new RunProgress(Guid.NewGuid(), RunStage.Started, Detail: "fine");

        // Another deployment sharing this database could write something this build
        // cannot parse. One bad message must not take down the listener that would have
        // delivered the next thousand.
        await using (var command = _dataSource!.CreateCommand("SELECT pg_notify($1, $2)"))
        {
            command.Parameters.Add(new NpgsqlParameter { Value = RunProgressChannel.Name });
            command.Parameters.Add(new NpgsqlParameter { Value = "{ this is not json" });
            await command.ExecuteNonQueryAsync();
        }

        var received = await PublishUntilReceivedAsync(publisher, reader, good);

        Assert.Equal(RunStage.Started, received.Stage);
        Assert.Equal("fine", received.Detail);
    }

    [SkippableFact]
    public async Task PublishingWithNobodyListening_IsNotAnError()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        // The ordinary case in production: runs execute whether or not a dashboard is
        // open. This has to be a no-op, not a throw, or every run would fail when
        // nobody was watching.
        await CreatePublisher().PublishAsync(
            new RunProgress(Guid.NewGuid(), RunStage.Started, Detail: "nobody is home"),
            default);
    }
}
