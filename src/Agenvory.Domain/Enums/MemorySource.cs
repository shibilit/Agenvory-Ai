namespace Agenvory.Domain.Enums;

/// <summary>
/// Where a memory came from.
/// </summary>
/// <remarks>
/// Worth recording because a memory is injected into future prompts. An operator-curated
/// fact and something a model inferred while reading a web page carry very different
/// weight, and only the stored source lets anyone tell them apart afterwards.
/// </remarks>
public enum MemorySource
{
    /// <summary>Written by a person through the API.</summary>
    Operator = 0,

    /// <summary>Written by an agent during a run.</summary>
    Agent = 1,

    /// <summary>Written by the platform itself.</summary>
    System = 2
}
