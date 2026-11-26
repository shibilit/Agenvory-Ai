using Agenvory.Infrastructure.AI.Claude;

namespace Agenvory.UnitTests.Infrastructure;

public class ModelPricingTests
{
    [Fact]
    public void EstimateCostUsd_PricesInputAndOutputSeparately()
    {
        // claude-opus-5-5: $4.00 per MTok input, $20.00 per MTok output.
        // (1000 * 4 + 500 * 20) / 1_000_000 = 0.014
        var cost = ModelPricing.EstimateCostUsd("claude-opus-5-5", inputTokens: 1000, outputTokens: 500);

        Assert.Equal(0.014m, cost);
    }

    [Fact]
    public void EstimateCostUsd_ChargesCachedReadsAtTheCacheRate()
    {
        // Cache reads are $0.20 per MTok, not the $4.00 input rate.
        var cost = ModelPricing.EstimateCostUsd(
            "claude-opus-5-5", inputTokens: 0, outputTokens: 0, cacheReadInputTokens: 1_000_000);

        Assert.Equal(0.20m, cost);
    }

    [Fact]
    public void EstimateCostUsd_ChargesCacheWritesAboveTheInputRate()
    {
        // Cache writes bill at 1.25x the input rate: 4.00 * 1.25 = 5.00 per MTok.
        var cost = ModelPricing.EstimateCostUsd(
            "claude-opus-5-5", inputTokens: 0, outputTokens: 0, cacheCreationInputTokens: 1_000_000);

        Assert.Equal(5.00m, cost);
    }

    [Fact]
    public void EstimateCostUsd_IsNullForAnUnknownModel()
    {
        // Null means "not calculated". Returning 0 would quietly understate a bill.
        Assert.Null(ModelPricing.EstimateCostUsd("some-future-model", 1000, 1000));
        Assert.Null(ModelPricing.EstimateCostUsd("", 1000, 1000));
    }

    [Fact]
    public void EstimateCostUsd_IgnoresModelIdCasing()
    {
        Assert.Equal(
            ModelPricing.EstimateCostUsd("claude-opus-5-5", 1000, 1000),
            ModelPricing.EstimateCostUsd("CLAUDE-OPUS-5-5", 1000, 1000));
    }

    [Fact]
    public void EstimateCostUsd_IsZeroForAZeroTokenCall()
    {
        Assert.Equal(0m, ModelPricing.EstimateCostUsd("claude-opus-5-5", 0, 0));
    }

    [Theory]
    [InlineData("claude-opus-5-5")]
    [InlineData("claude-sonnet-5-5")]
    [InlineData("claude-haiku-5-5")]
    public void IsKnown_CoversTheCurrentModelsWeDefaultTo(string model)
    {
        Assert.True(ModelPricing.IsKnown(model));
    }

    [Fact]
    public void OutputIsNeverCheaperThanInput_ForEveryPricedModel()
    {
        foreach (var model in ModelPricing.KnownModels)
        {
            var inputOnly = ModelPricing.EstimateCostUsd(model, 1_000_000, 0);
            var outputOnly = ModelPricing.EstimateCostUsd(model, 0, 1_000_000);

            Assert.True(
                outputOnly > inputOnly,
                $"{model}: output tokens should cost more than input tokens.");
        }
    }
}
