using Agenvory.Domain.Enums;

namespace Agenvory.Application.Interfaces;

/// <summary>
/// Durable facts an organization's agents can recall across runs. Every method is
/// tenant-scoped: a memory must never cross an organization boundary.
/// </summary>
public interface IMemoryService
{
    /// <summary>Stores a memory and returns it with its assigned id.</summary>
    Task<StoredMemory> RememberAsync(NewMemory memory, CancellationToken cancellationToken);

    /// <summary>
    /// Memories matching a query, best match first, bounded by
    /// <c>MemoryOptions.MaxRecallResults</c>. Expired memories are never returned.
    /// </summary>
    /// <remarks>
    /// This is what reaches a model's prompt, which is why expiry is applied here rather
    /// than by a job that deletes rows: the recall path is the one place it must hold, and
    /// an expired memory stays readable through <see cref="ListAsync"/> for audit.
    /// </remarks>
    Task<IReadOnlyList<MemoryMatch>> RecallAsync(
        MemoryQuery query,
        CancellationToken cancellationToken);

    /// <summary>
    /// Memories for this tenant, newest first. Unlike recall, this is an operator view:
    /// <paramref name="includeExpired"/> exists so a person can see what has aged out.
    /// </summary>
    Task<IReadOnlyList<StoredMemory>> ListAsync(
        string? category,
        int limit,
        bool includeExpired,
        CancellationToken cancellationToken);

    /// <summary>The memory, or null if this tenant has no such memory.</summary>
    Task<StoredMemory?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a memory outright. False if this tenant has no such memory.
    /// </summary>
    /// <remarks>
    /// A real delete, not an expiry. Expiry is for a fact that stopped being true; this is
    /// for one that should never have been stored — a wrong fact, or something an agent
    /// absorbed from untrusted content. Leaving that row readable is not the auditability
    /// anyone wanted.
    /// </remarks>
    Task<bool> ForgetAsync(Guid id, CancellationToken cancellationToken);
}

/// <param name="Source">
/// Where this came from. Set by the caller rather than inferred, because the API and an
/// agent tool reach the same method and must not be able to pass for one another.
/// </param>
/// <param name="ExpiresAt">Null means it does not expire.</param>
public sealed record NewMemory(
    string Content,
    string? Category = null,
    string? Metadata = null,
    MemorySource Source = MemorySource.Operator,
    Guid? CreatedByRunId = null,
    DateTimeOffset? ExpiresAt = null
);

/// <param name="Text">
/// Free text. Matched against content and category by PostgreSQL full-text search, so
/// word order and inflection do not have to line up. Blank returns the most recent
/// memories instead of nothing — a run with no obvious search terms should still get
/// the organization's standing facts.
/// </param>
/// <param name="Category">Restricts the search to one category, when given.</param>
public sealed record MemoryQuery(
    string Text,
    string? Category = null,
    int? Limit = null
);

/// <param name="Rank">
/// The <c>ts_rank</c> score, carried through so a caller can see why one memory came
/// above another rather than having to trust the order.
/// </param>
public sealed record MemoryMatch(StoredMemory Memory, double Rank);

/// <summary>
/// A stored memory, as the Application layer sees it.
/// </summary>
/// <remarks>
/// Deliberately not the <c>Memory</c> entity: recall reads through a raw SQL query for
/// the ranked search, and a detached half-populated entity invites someone downstream to
/// treat it as tracked and save it back.
/// </remarks>
public sealed record StoredMemory(
    Guid Id,
    string Content,
    string? Category,
    string? Metadata,
    MemorySource Source,
    Guid? CreatedByRunId,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt
)
{
    public bool IsExpired(DateTimeOffset now) => ExpiresAt is not null && ExpiresAt <= now;
}
