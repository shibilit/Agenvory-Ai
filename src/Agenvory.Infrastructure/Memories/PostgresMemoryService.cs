using System.Data;
using System.Text.Json;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Memories;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using MemoryEntity = Agenvory.Domain.Entities.Memory;

namespace Agenvory.Infrastructure.Memories;

/// <inheritdoc cref="IMemoryService"/>
public sealed class PostgresMemoryService : IMemoryService
{
    /// <summary>
    /// The ranked search. Three things about this query are load-bearing.
    /// <para>
    /// <b>The tenant filter is written out by hand.</b> A global query filter constrains
    /// LINQ, and this is not LINQ — so <c>organization_id = $1</c> is the only thing
    /// standing between one organization and another's memories. It comes from
    /// <see cref="ITenantContext"/>, never from a caller.
    /// </para>
    /// <para>
    /// <b>The query text becomes a tsquery inside PostgreSQL, not by string building.</b>
    /// <c>websearch_to_tsquery</c> accepts arbitrary text without throwing, which
    /// <c>to_tsquery</c> does not — and the text here is a user request or something a
    /// model composed, so it will contain quotes, colons and ampersands sooner or later.
    /// </para>
    /// <para>
    /// <b>The <c>and</c> operators are rewritten to <c>or</c>.</b> Every
    /// <c>*_to_tsquery</c> function ANDs its terms, so recalling against a forty-word
    /// request would demand a memory containing all forty words and return nothing at all.
    /// Rewriting the already-sanitized tsquery's text is the standard way to get OR
    /// semantics; <c>ts_rank</c> then does the real work, scoring a memory that matched
    /// six terms above one that matched two. Phrase operators from quoted input survive,
    /// because only the AND operator is replaced.
    /// </para>
    /// </summary>
    private const string SearchSql = """
        WITH q AS (
            SELECT replace(
                websearch_to_tsquery('english', $2)::text, '&', '|')::tsquery AS query
        )
        SELECT m.id, m.content, m.category, m.metadata, m.source,
               m.created_by_run_id, m.expires_at, m.created_at,
               ts_rank(m.search_vector, q.query) AS rank
        FROM memories m, q
        WHERE m.organization_id = $1
          AND (m.expires_at IS NULL OR m.expires_at > $3)
          AND ($4::text IS NULL OR m.category = $4)
          AND m.search_vector @@ q.query
        ORDER BY rank DESC, m.created_at DESC
        LIMIT $5
        """;

    private readonly AppDbContext _context;
    private readonly ITenantContext _tenant;
    private readonly MemoryOptions _options;
    private readonly ILogger<PostgresMemoryService> _logger;

    public PostgresMemoryService(
        AppDbContext context,
        ITenantContext tenant,
        IOptions<MemoryOptions> options,
        ILogger<PostgresMemoryService> logger)
    {
        _context = context;
        _tenant = tenant;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<StoredMemory> RememberAsync(
        NewMemory memory,
        CancellationToken cancellationToken)
    {
        var content = (memory.Content ?? string.Empty).Trim();

        if (content.Length == 0)
        {
            throw new ArgumentException("A memory must have content.", nameof(memory));
        }

        if (content.Length > _options.MaxContentCharacters)
        {
            throw new ArgumentException(
                $"A memory may be at most {_options.MaxContentCharacters} characters; " +
                $"this one is {content.Length}.",
                nameof(memory));
        }

        // Validated here rather than left to the jsonb column. Postgres would reject it
        // too, but as a database exception surfacing from SaveChanges as a 500 — and when
        // an agent is the writer, a readable message is what lets it correct the call.
        if (!string.IsNullOrWhiteSpace(memory.Metadata))
        {
            try
            {
                using var _ = JsonDocument.Parse(memory.Metadata);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException(
                    $"Metadata must be valid JSON: {ex.Message}", nameof(memory));
            }
        }

        var entity = new MemoryEntity
        {
            // From the tenant context, never from the caller. A query filter constrains
            // reads only; an insert still has to put the row in the right organization.
            OrganizationId = _tenant.OrganizationId,
            Content = content,
            Category = string.IsNullOrWhiteSpace(memory.Category)
                ? null
                : memory.Category.Trim(),
            Metadata = string.IsNullOrWhiteSpace(memory.Metadata) ? null : memory.Metadata,
            Source = memory.Source,
            CreatedByRunId = memory.CreatedByRunId,
            ExpiresAt = memory.ExpiresAt
        };

        _context.Memories.Add(entity);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Stored memory {MemoryId} from {Source} ({Length} chars, category {Category})",
            entity.Id, entity.Source, content.Length, entity.Category ?? "none");

        return Map(entity);
    }

    public async Task<IReadOnlyList<MemoryMatch>> RecallAsync(
        MemoryQuery query,
        CancellationToken cancellationToken)
    {
        // Gates recall only, not ListAsync: switching memory off should stop memories
        // reaching prompts, which is the consequential half, while leaving an operator
        // able to read and curate what is stored.
        if (!_options.Enabled)
        {
            return [];
        }

        var limit = Math.Clamp(
            query.Limit ?? _options.MaxRecallResults, 1, _options.MaxRecallResults);
        var category = string.IsNullOrWhiteSpace(query.Category) ? null : query.Category.Trim();
        var text = (query.Text ?? string.Empty).Trim();

        // No search terms is not an error. A run whose request yields nothing to search on
        // should still see the organization's standing facts, so fall back to the most
        // recent. A query that *does* have terms and matches nothing returns nothing —
        // falling back there would feed a prompt memories that have no bearing on it.
        var matches = text.Length == 0
            ? await ListRecentAsync(category, limit, cancellationToken)
            : await SearchAsync(text, category, limit, cancellationToken);

        return ApplyCharacterBudget(matches);
    }

    private async Task<List<MemoryMatch>> SearchAsync(
        string text,
        string? category,
        int limit,
        CancellationToken cancellationToken)
    {
        var connection = (NpgsqlConnection)_context.Database.GetDbConnection();
        var opened = connection.State != ConnectionState.Open;

        if (opened)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = new NpgsqlCommand(SearchSql, connection);
            command.Parameters.Add(new NpgsqlParameter
            {
                Value = _tenant.OrganizationId,
                NpgsqlDbType = NpgsqlDbType.Uuid
            });
            command.Parameters.Add(new NpgsqlParameter
            {
                Value = text,
                NpgsqlDbType = NpgsqlDbType.Text
            });
            command.Parameters.Add(new NpgsqlParameter
            {
                Value = DateTimeOffset.UtcNow,
                NpgsqlDbType = NpgsqlDbType.TimestampTz
            });
            command.Parameters.Add(new NpgsqlParameter
            {
                Value = category ?? (object)DBNull.Value,
                NpgsqlDbType = NpgsqlDbType.Text
            });
            command.Parameters.Add(new NpgsqlParameter
            {
                Value = limit,
                NpgsqlDbType = NpgsqlDbType.Integer
            });

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);

            var matches = new List<MemoryMatch>();

            while (await reader.ReadAsync(cancellationToken))
            {
                matches.Add(new MemoryMatch(
                    new StoredMemory(
                        Id: reader.GetGuid(0),
                        Content: reader.GetString(1),
                        Category: reader.IsDBNull(2) ? null : reader.GetString(2),
                        Metadata: reader.IsDBNull(3) ? null : reader.GetString(3),
                        Source: ReadSource(reader.GetString(4)),
                        CreatedByRunId: reader.IsDBNull(5) ? null : reader.GetGuid(5),
                        ExpiresAt: reader.IsDBNull(6)
                            ? null
                            : reader.GetFieldValue<DateTimeOffset>(6),
                        CreatedAt: reader.GetFieldValue<DateTimeOffset>(7)),
                    Rank: reader.GetFloat(8)));
            }

            return matches;
        }
        finally
        {
            // Only close what this method opened. EF owns the connection otherwise, and
            // closing one it is holding open for a transaction would break the caller.
            if (opened)
            {
                await connection.CloseAsync();
            }
        }
    }

    private async Task<List<MemoryMatch>> ListRecentAsync(
        string? category,
        int limit,
        CancellationToken cancellationToken)
    {
        var entities = await Filtered(category, includeExpired: false, DateTimeOffset.UtcNow)
            .OrderByDescending(m => m.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);

        // Rank 0: nothing was scored. Reporting a fabricated relevance for a query that
        // had no terms would make the number meaningless everywhere else.
        return entities.Select(e => new MemoryMatch(Map(e), 0d)).ToList();
    }

    public async Task<IReadOnlyList<StoredMemory>> ListAsync(
        string? category,
        int limit,
        bool includeExpired,
        CancellationToken cancellationToken)
    {
        var normalized = string.IsNullOrWhiteSpace(category) ? null : category.Trim();

        var entities = await Filtered(normalized, includeExpired, DateTimeOffset.UtcNow)
            .OrderByDescending(m => m.CreatedAt)
            .Take(Math.Clamp(limit, 1, 500))
            .ToListAsync(cancellationToken);

        return entities.Select(Map).ToList();
    }

    public async Task<StoredMemory?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var entity = await _context.Memories
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == id, cancellationToken);

        return entity is null ? null : Map(entity);
    }

    public async Task<bool> ForgetAsync(Guid id, CancellationToken cancellationToken)
    {
        // Loaded through the filtered set first, so another tenant's id is a miss rather
        // than a delete.
        var entity = await _context.Memories
            .FirstOrDefaultAsync(m => m.Id == id, cancellationToken);

        if (entity is null)
        {
            return false;
        }

        _context.Memories.Remove(entity);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Deleted memory {MemoryId}", id);
        return true;
    }

    /// <summary>
    /// Tenant scoping comes from the context's query filter; this adds only category and
    /// expiry.
    /// </summary>
    private IQueryable<MemoryEntity> Filtered(
        string? category,
        bool includeExpired,
        DateTimeOffset now)
    {
        var query = _context.Memories.AsNoTracking();

        if (category is not null)
        {
            query = query.Where(m => m.Category == category);
        }

        if (!includeExpired)
        {
            query = query.Where(m => m.ExpiresAt == null || m.ExpiresAt > now);
        }

        return query;
    }

    /// <summary>
    /// Trims the list to <c>MaxRecallCharacters</c>, dropping whole memories from the end.
    /// </summary>
    /// <remarks>
    /// Whole memories, because the list is ordered by relevance: cutting the text of a
    /// memory in half would hand the model a sentence that stops mid-fact, which is worse
    /// than it not being there. The weakest matches go first.
    /// </remarks>
    private List<MemoryMatch> ApplyCharacterBudget(List<MemoryMatch> matches)
    {
        var kept = new List<MemoryMatch>(matches.Count);
        var used = 0;

        foreach (var match in matches)
        {
            var length = match.Memory.Content.Length;

            if (kept.Count > 0 && used + length > _options.MaxRecallCharacters)
            {
                _logger.LogDebug(
                    "Recall budget reached at {Kept} of {Total} memories ({Used} chars)",
                    kept.Count, matches.Count, used);
                break;
            }

            kept.Add(match);
            used += length;
        }

        return kept;
    }

    /// <summary>
    /// Reads the stored source name, falling back to <see cref="MemorySource.Agent"/>.
    /// </summary>
    /// <remarks>
    /// An unrecognized value means a row written by a version of this code that knew a
    /// source this one does not. Agent is the least-trusted member, so an unknown
    /// provenance is reported as the weakest rather than as operator-curated — the failure
    /// mode of guessing upwards is a model treating unverified text as established fact.
    /// </remarks>
    private MemorySource ReadSource(string stored)
    {
        if (Enum.TryParse<MemorySource>(stored, ignoreCase: true, out var source))
        {
            return source;
        }

        _logger.LogWarning(
            "Memory has unrecognized source {Source}; treating it as Agent", stored);
        return MemorySource.Agent;
    }

    private static StoredMemory Map(MemoryEntity entity) => new(
        entity.Id,
        entity.Content,
        entity.Category,
        entity.Metadata,
        entity.Source,
        entity.CreatedByRunId,
        entity.ExpiresAt,
        entity.CreatedAt);
}
