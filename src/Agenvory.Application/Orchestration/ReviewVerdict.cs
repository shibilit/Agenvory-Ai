using Agenvory.Application.Agents.Reviewer;

namespace Agenvory.Application.Orchestration;

/// <summary>
/// Reads the Reviewer's verdict line.
/// </summary>
public static class ReviewVerdict
{
    private const string Prefix = "VERDICT:";

    /// <summary>
    /// True only when a verdict line says APPROVED.
    /// </summary>
    /// <remarks>
    /// A missing or unreadable verdict counts as not approved. Treating an unparseable
    /// line as approval would wave work through on a formatting slip, which is the
    /// worse failure: the cost of a needless revision round is one extra agent call,
    /// the cost of a false approval is a wrong deliverable reaching the user.
    /// </remarks>
    public static bool IsApproved(string? reviewOutput)
    {
        if (string.IsNullOrWhiteSpace(reviewOutput))
        {
            return false;
        }

        foreach (var line in reviewOutput.Split('\n', StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return line[Prefix.Length..]
                .Trim()
                .Equals(ReviewerAgent.ApprovedVerdict, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }
}
