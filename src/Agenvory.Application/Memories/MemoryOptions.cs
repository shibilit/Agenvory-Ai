using System.ComponentModel.DataAnnotations;

namespace Agenvory.Application.Memories;

/// <summary>
/// Limits on what agents may remember and how much of it reaches a prompt. Bound from
/// the <c>Memory</c> configuration section.
/// </summary>
/// <remarks>
/// Memory is the first feature in this system where output from one run becomes input to
/// the next, so every bound here exists to stop that loop growing without limit: an agent
/// that writes a memory each run, recalling all of them next time, would push its own
/// context window and token budget up run after run with nobody having asked for it.
/// </remarks>
public sealed class MemoryOptions
{
    public const string SectionName = "Memory";

    /// <summary>
    /// Whether agents are given recalled memories at all. On: recall is the point of the
    /// feature, and it is read-only. Writing is governed separately by
    /// <see cref="AllowAgentWrites"/>.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Whether an agent may write to memory during a run.
    /// </summary>
    /// <remarks>
    /// Off by default, and deliberately so. An agent writes what it concluded, and what it
    /// concluded may have come from a web page it was asked to read. A stored memory is
    /// injected into later prompts, so a single poisoned write becomes persistent influence
    /// over every future run in that organization — a prompt injection with a much longer
    /// life than the run it arrived in. Curating memory through the API keeps a person in
    /// that path.
    /// </remarks>
    public bool AllowAgentWrites { get; set; }

    /// <summary>How many memories one recall may return.</summary>
    [Range(1, 50)]
    public int MaxRecallResults { get; set; } = 8;

    /// <summary>
    /// Total characters of recalled memory that may be added to one prompt. Reached first,
    /// this truncates the list rather than the text of a memory — half a fact is worse
    /// than one fact fewer.
    /// </summary>
    [Range(500, 100_000)]
    public int MaxRecallCharacters { get; set; } = 8_000;

    /// <summary>Largest single memory that may be stored.</summary>
    [Range(100, 100_000)]
    public int MaxContentCharacters { get; set; } = 10_000;
}
