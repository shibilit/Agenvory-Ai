namespace Agenvory.Infrastructure.AI.Claude;

/// <summary>
/// First-party Anthropic API list prices, USD per million tokens, as published in
/// November 2026. Used only to estimate cost for the usage ledger — it is an estimate,
/// not a bill, and Anthropic's invoice is the authority.
/// </summary>
/// <remarks>
/// These are first-party API rates. Amazon Bedrock and Vertex AI are partner-operated
/// and priced separately, so this table does not apply there. Prices change: an unknown
/// model yields a null estimate rather than a wrong number.
/// </remarks>
public static class ModelPricing
{
    private const decimal PerMillion = 1_000_000m;

    private sealed record Price(decimal Input, decimal Output, decimal CacheRead);

    private static readonly Dictionary<string, Price> Prices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["claude-opus-5-5"] = new(4.00m, 20.00m, 0.20m),
        ["claude-opus-5"] = new(5.00m, 25.00m, 0.50m),
        ["claude-opus-4-8"] = new(5.00m, 25.00m, 0.50m),
        ["claude-sonnet-5-5"] = new(2.00m, 10.00m, 0.10m),
        ["claude-sonnet-5"] = new(2.00m, 10.00m, 0.20m),
        ["claude-haiku-5-5"] = new(0.10m, 0.50m, 0.01m),
        ["claude-fable-5-2"] = new(8.00m, 40.00m, 0.20m),
    };

    /// <summary>
    /// Estimated USD cost of one call, or null when the model is not in the table.
    /// Cached-read input is billed at the cheaper cache rate, so it is counted
    /// separately and excluded from the full-price input count.
    /// </summary>
    public static decimal? EstimateCostUsd(
        string model,
        int inputTokens,
        int outputTokens,
        int cacheReadInputTokens = 0,
        int cacheCreationInputTokens = 0)
    {
        if (string.IsNullOrWhiteSpace(model) || !Prices.TryGetValue(model, out var price))
        {
            return null;
        }

        // Cache writes are billed above the base input rate; 1.25x is the standard
        // 5-minute-TTL multiplier.
        const decimal cacheWriteMultiplier = 1.25m;

        var cost =
            (inputTokens * price.Input
             + outputTokens * price.Output
             + cacheReadInputTokens * price.CacheRead
             + cacheCreationInputTokens * price.Input * cacheWriteMultiplier)
            / PerMillion;

        return decimal.Round(cost, 8, MidpointRounding.AwayFromZero);
    }

    /// <summary>True when this application knows how to price the given model.</summary>
    public static bool IsKnown(string model) =>
        !string.IsNullOrWhiteSpace(model) && Prices.ContainsKey(model);

    public static IReadOnlyCollection<string> KnownModels => Prices.Keys;
}
