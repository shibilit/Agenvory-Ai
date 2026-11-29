using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Agenvory.Infrastructure.Approvals;

/// <inheritdoc cref="IApprovalService"/>
public sealed class EfApprovalService : IApprovalService
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenant;
    private readonly ILogger<EfApprovalService> _logger;

    public EfApprovalService(
        AppDbContext context,
        ITenantContext tenant,
        ILogger<EfApprovalService> logger)
    {
        _context = context;
        _tenant = tenant;
        _logger = logger;
    }

    public async Task<ApprovalRequest?> RequestAsync(
        NewApprovalRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var approval = new Approval
        {
            // From the tenant context, never the caller. A query filter constrains
            // reads; an insert still has to land in the right organization.
            OrganizationId = _tenant.OrganizationId,
            AgentRunId = request.RunId,
            ActionDescription = Describe(request),
            ActionPayload = request.ActionPayload,
            Status = ApprovalStatus.Pending,
        };

        try
        {
            _context.Approvals.Add(approval);
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            // Swallowed, like the tool audit recorder beside it. The caller is a tool
            // call that is being refused either way; failing it a second time because
            // the queue entry could not be written helps nobody, and the refusal
            // itself is already in tool_executions.
            _logger.LogError(
                ex,
                "Could not record an approval request for {ToolName} on run {RunId}.",
                request.ToolName, request.RunId);

            return null;
        }

        _logger.LogInformation(
            "Approval {ApprovalId} requested for {ToolName} on run {RunId}.",
            approval.Id, request.ToolName, request.RunId);

        return Map(approval);
    }

    public async Task<IReadOnlyList<ApprovalRequest>> ListAsync(
        ApprovalStatus? status,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = _context.Approvals.AsNoTracking();

        if (status is not null)
        {
            query = query.Where(a => a.Status == status);
        }

        var approvals = await query
            .OrderByDescending(a => a.CreatedAt)
            .Take(Math.Clamp(limit, 1, 500))
            .ToListAsync(cancellationToken);

        return approvals.Select(Map).ToList();
    }

    public async Task<ApprovalRequest?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var approval = await _context.Approvals
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == id, cancellationToken);

        return approval is null ? null : Map(approval);
    }

    public async Task<ApprovalRequest?> DecideAsync(
        Guid id,
        bool approved,
        Guid? decidedBy,
        string? note,
        CancellationToken cancellationToken)
    {
        // Pending in the predicate, not checked afterwards: two operators answering at
        // once would otherwise both load it, both decide, and the second would quietly
        // overwrite the first. This way the loser finds nothing and gets a 404 — the
        // same answer an unknown id gives, which is correct, because by then there is
        // no pending request with that id.
        var approval = await _context.Approvals
            .FirstOrDefaultAsync(
                a => a.Id == id && a.Status == ApprovalStatus.Pending, cancellationToken);

        if (approval is null)
        {
            return null;
        }

        approval.Status = approved ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
        approval.DecidedBy = decidedBy;
        approval.DecidedAt = DateTimeOffset.UtcNow;
        approval.DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Approval {ApprovalId} was {Status} by {DecidedBy}.",
            approval.Id, approval.Status, decidedBy?.ToString() ?? "an unidentified caller");

        return Map(approval);
    }

    /// <summary>
    /// The line an operator reads in the queue.
    /// </summary>
    /// <remarks>
    /// Written here rather than taken from the caller so every row reads the same way,
    /// and so the agent's name is in it — "the automation agent wanted to send email"
    /// is a different decision from the same request by something else.
    /// </remarks>
    private static string Describe(NewApprovalRequest request) =>
        string.IsNullOrWhiteSpace(request.AgentName)
            ? $"'{request.ToolName}' was requested. {request.ActionDescription}"
            : $"The {request.AgentName} agent requested '{request.ToolName}'. " +
              request.ActionDescription;

    private static ApprovalRequest Map(Approval approval) => new(
        approval.Id,
        approval.AgentRunId,
        approval.ActionDescription,
        approval.ActionPayload,
        approval.Status,
        approval.DecidedBy,
        approval.DecidedAt,
        approval.DecisionNote,
        approval.CreatedAt);
}
