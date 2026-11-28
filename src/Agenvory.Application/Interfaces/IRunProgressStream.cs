namespace Agenvory.Application.Interfaces;

/// <summary>
/// The reading half of run progress: every event published by any worker, in one stream.
/// </summary>
/// <remarks>
/// <para>
/// Cross-process by nature. The API hosts the connection a browser subscribes to, and
/// the Worker is where runs actually execute, so progress has to travel between them.
/// Deliberately **not** tenant-scoped: one reader in the API serves every organization,
/// and filtering to the right subscribers happens where the subscribers are known.
/// </para>
/// <para>
/// The stream is lossy on purpose. A reader that is not listening when an event is
/// published does not receive it later, and nothing retries. That is the correct
/// trade for a progress feed — the durable record is <c>agent_runs</c>, so a client
/// that missed something re-reads the run — but it does mean nothing may depend on
/// having seen every message.
/// </para>
/// </remarks>
public interface IRunProgressStream
{
    IAsyncEnumerable<RunProgress> ReadAllAsync(CancellationToken cancellationToken);
}
