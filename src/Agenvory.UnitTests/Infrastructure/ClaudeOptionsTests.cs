using System.ComponentModel.DataAnnotations;
using Agenvory.Infrastructure.AI.Claude;

namespace Agenvory.UnitTests.Infrastructure;

/// <summary>
/// These options are validated at startup, so a malformed one must be a boot failure
/// rather than a 400 on the first user request — with one deliberate exception, the
/// API key, which is allowed to be absent.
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
        Assert.True(options.IsConfigured);
    }

    [Fact]
    public void Defaults_UseTheCurrentDefaultModel()
    {
        var options = new ClaudeOptions();

        Assert.Equal("claude-opus-5-5", options.Model);
        Assert.True(ModelPricing.IsKnown(options.Model));
    }

    [Fact]
    public void MissingApiKey_DoesNotStopTheApplicationStarting()
    {
        var options = new ClaudeOptions { ApiKey = "" };

        // This used to be a validation error, and the application refused to boot. That
        // was right when calling Claude was all it did; once the same process served
        // authentication, the dashboard, memory and run history, it meant nobody could
        // sign up without an Anthropic key. The key is now optional to start.
        Assert.Empty(Validate(options));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void WithoutAnApiKey_TheDeploymentReportsItCannotCallClaude(string? apiKey)
    {
        // Optional is not the same as silent. Something has to be able to tell that the
        // model is unreachable — the startup warning and the provider's own error both
        // read this, and a blank key must not simply be sent to Anthropic to come back
        // as an unexplained 401.
        var options = new ClaudeOptions { ApiKey = apiKey! };

        Assert.False(options.IsConfigured);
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
