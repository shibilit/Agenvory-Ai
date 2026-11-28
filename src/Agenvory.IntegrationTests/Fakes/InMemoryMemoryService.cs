using Agenvory.Application.Interfaces;
using Agenvory.Application.Memories;

namespace Agenvory.IntegrationTests.Fakes;

/// <summary>
/// An in-memory <see cref="IMemoryService"/> for the API tests, so the endpoints can be
/// exercised through the real host without a running PostgreSQL.
/// </summary>
/// <remarks>
/// It reproduces the rules the endpoints depend on — expiry applied on read, a content
/// limit, JSON metadata, a real delete — and nothing else. Its ranking is a crude term
/// overlap, deliberately: the real ranking is a generated <c>tsvector</c> and
/// <c>ts_rank</c>, which only PostgreSQL can be trusted to reproduce, and pretending
/// otherwise here would be a test asserting against a second implementation of the
/// feature. <c>Persistence/MemoryRecallTests</c> covers the real one.
/// </remarks>
public sealed class InMemoryMemoryService : IMemoryService
{
    private readonly List<StoredMemory> _memories = [];

    public const int MaxContentCharacters = 10_000;

    public IReadOnlyList<StoredMemory> All => _memories;

    public void Reset() => _memories.Clear();

    public StoredMemory Seed(StoredMemory memory)
    {
        _memories.Add(memory);
        return memory;
    }

    public Task<StoredMemory> RememberAsync(
        NewMemory memory, CancellationToken cancellationToken)
    {
        var content = (memory.Content ?? string.Empty).Trim();

        if (content.Length == 0)
        {
            throw new ArgumentException("A memory must have content.", nameof(memory));
        }

        if (content.Length > MaxContentCharacters)
        {
            throw new ArgumentException(
                $"A memory may be at most {MaxContentCharacters} characters.", nameof(memory));
        }

        if (!string.IsNullOrWhiteSpace(memory.Metadata))
        {
            try
            {
                using var _ = System.Text.Json.JsonDocument.Parse(memory.Metadata);
            }
            catch (System.Text.Json.JsonException ex)
            {
                throw new ArgumentException(
                    $"Metadata must be valid JSON: {ex.Message}", nameof(memory));
            }
        }

        var stored = new StoredMemory(
            Guid.NewGuid(),
            content,
            string.IsNullOrWhiteSpace(memory.Category) ? null : memory.Category.Trim(),
            string.IsNullOrWhiteSpace(memory.Metadata) ? null : memory.Metadata,
            memory.Source,
            memory.CreatedByRunId,
            memory.ExpiresAt,
            DateTimeOffset.UtcNow);

        _memories.Add(stored);
        return Task.FromResult(stored);
    }

    public Task<IReadOnlyList<MemoryMatch>> RecallAsync(
        MemoryQuery query, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var live = _memories.Where(m => !m.IsExpired(now));

        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            live = live.Where(m =>
                string.Equals(m.Category, query.Category.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        var terms = (query.Text ?? string.Empty)
            .Split([' ', ',', '.', ';', ':'], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length > 2)
            .ToList();

        IEnumerable<MemoryMatch> matches = terms.Count == 0
            ? live.OrderByDescending(m => m.CreatedAt).Select(m => new MemoryMatch(m, 0d))
            : live
                .Select(m => new MemoryMatch(m, Score(m, terms)))
                .Where(m => m.Rank > 0d)
                .OrderByDescending(m => m.Rank);

        return Task.FromResult<IReadOnlyList<MemoryMatch>>(
            matches.Take(query.Limit ?? 8).ToList());
    }

    private static double Score(StoredMemory memory, List<string> terms)
    {
        var haystack = $"{memory.Content} {memory.Category}";

        return terms.Count(term =>
            haystack.Contains(term, StringComparison.OrdinalIgnoreCase)) / (double)terms.Count;
    }

    public Task<IReadOnlyList<StoredMemory>> ListAsync(
        string? category, int limit, bool includeExpired, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var all = _memories.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(category))
        {
            all = all.Where(m =>
                string.Equals(m.Category, category.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (!includeExpired)
        {
            all = all.Where(m => !m.IsExpired(now));
        }

        return Task.FromResult<IReadOnlyList<StoredMemory>>(
            all.OrderByDescending(m => m.CreatedAt).Take(Math.Clamp(limit, 1, 500)).ToList());
    }

    public Task<StoredMemory?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(_memories.FirstOrDefault(m => m.Id == id));

    public Task<bool> ForgetAsync(Guid id, CancellationToken cancellationToken)
    {
        var existing = _memories.FirstOrDefault(m => m.Id == id);

        if (existing is null)
        {
            return Task.FromResult(false);
        }

        _memories.Remove(existing);
        return Task.FromResult(true);
    }
}
