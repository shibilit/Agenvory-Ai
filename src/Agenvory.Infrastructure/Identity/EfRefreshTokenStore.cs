using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Agenvory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Agenvory.Infrastructure.Identity;

/// <inheritdoc cref="IRefreshTokenStore"/>
/// <remarks>
/// Refresh tokens carry an organization but are **not** tenant-filtered, and that is
/// deliberate: a token is presented before there is a tenant, and the lookup is by a
/// 256-bit hash nobody can guess. Filtering by a tenant that is not yet established
/// would simply make every refresh return nothing.
/// </remarks>
public sealed class EfRefreshTokenStore : IRefreshTokenStore
{
    private readonly AppDbContext _context;

    public EfRefreshTokenStore(AppDbContext context) => _context = context;

    public async Task AddAsync(RefreshToken token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);

        _context.RefreshTokens.Add(token);
        await _context.SaveChangesAsync(cancellationToken);
    }

    public Task<RefreshToken?> FindByHashAsync(
        string tokenHash,
        CancellationToken cancellationToken) =>
        _context.RefreshTokens
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

    public async Task RevokeAsync(Guid tokenId, string reason, CancellationToken cancellationToken)
    {
        await _context.RefreshTokens
            .Where(t => t.Id == tokenId && t.RevokedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(t => t.RevokedAt, DateTimeOffset.UtcNow)
                    .SetProperty(t => t.RevokedReason, reason),
                cancellationToken);
    }

    public async Task RevokeSessionAsync(
        Guid sessionId,
        string reason,
        CancellationToken cancellationToken)
    {
        // One statement rather than load-then-save: this runs on the reuse-detection
        // path, where the gap between reading and writing is exactly the window a second
        // caller could refresh through.
        await _context.RefreshTokens
            .Where(t => t.SessionId == sessionId && t.RevokedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(t => t.RevokedAt, DateTimeOffset.UtcNow)
                    .SetProperty(t => t.RevokedReason, reason),
                cancellationToken);
    }

    public async Task RevokeAllForUserAsync(
        Guid userId,
        string reason,
        CancellationToken cancellationToken)
    {
        await _context.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(t => t.RevokedAt, DateTimeOffset.UtcNow)
                    .SetProperty(t => t.RevokedReason, reason),
                cancellationToken);
    }
}
