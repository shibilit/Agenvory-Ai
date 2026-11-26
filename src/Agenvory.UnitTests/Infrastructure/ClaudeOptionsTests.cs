using System.ComponentModel.DataAnnotations;
using Agenvory.Infrastructure.AI.Claude;

namespace Agenvory.UnitTests.Infrastructure;

/// <summary>
/// These options are validated at startup, so a misconfiguration must be a boot
/// failure rather than a 500 on the first user request.
/// </summary>
public class ClaudeOptionsTests
{
    private static IReadOnlyList<ValidationResult> Validate(ClaudeOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, true);
        return results;
    }

    [Fact]
    public void Defaults_AreValid_OnceAnApiKeyIsSupplied()
    {
        var options = new ClaudeOptions { ApiKey = "sk-ant-test" };

        Assert.Empty(Validate(options));
    }

    [Fact]
    public void Defaults_UseTheCurrentDefaultModel()
    {
        var options = new ClaudeOptions();

        Assert.Equal("claude-opus-5-5", options.Model);
        Assert.True(ModelPricing.IsKnown(options.Model));
    }

    [Fact]
    public void MissingApiKey_IsRejected()
    {
        var errors = Validate(new ClaudeOptions { ApiKey = "" });

        Assert.Contains(errors, e => e.MemberNames.Contains(nameof(ClaudeOptions.ApiKey)));
    }

    [Theory]
    [InlineData("low")]
    [InlineData("medium")]
    [InlineData("high")]
    [InlineData("xhigh")]
    [InlineData("max")]
    public void SupportedEffortLevels_AreAccepted(string effort)
    {
        var errors = Validate(new ClaudeOptions { ApiKey = "sk-ant-test", Effort = effort });

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("extreme")]
    [InlineData("HIGH")]
    [InlineData("")]
    public void UnsupportedEffortLevels_AreRejected(string effort)
    {
        var errors = Validate(new ClaudeOptions { ApiKey = "sk-ant-test", Effort = effort });

        Assert.Contains(errors, e => e.MemberNames.Contains(nameof(ClaudeOptions.Effort)));
    }

    [Fact]
    public void MaxTokens_IsNotAllowedToBeTinyEnoughToTruncateEveryReply()
    {
        var errors = Validate(new ClaudeOptions { ApiKey = "sk-ant-test", MaxTokens = 10 });

        Assert.Contains(errors, e => e.MemberNames.Contains(nameof(ClaudeOptions.MaxTokens)));
    }

    [Fact]
    public void MaxTokens_DefaultsHighEnoughToAvoidRoutineTruncation()
    {
        Assert.True(new ClaudeOptions().MaxTokens >= 16_000);
    }

    [Fact]
    public void RefusalFallback_IsOnByDefault()
    {
        Assert.True(new ClaudeOptions().EnableRefusalFallback);
    }
}
