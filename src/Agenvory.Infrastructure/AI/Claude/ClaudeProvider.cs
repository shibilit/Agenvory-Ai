using System.Diagnostics;
using System.Text.Json;
using Agenvory.Application.Exceptions;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Tools;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Agenvory.Infrastructure.AI.Claude;

/// <summary>
/// <see cref="IAIProvider"/> on Anthropic's Messages API, through the official SDK,
/// including the tool-use loop.
/// </summary>
/// <remarks>
/// Uses the beta message endpoint so server-side refusal fallback is available. With
/// no beta flags set the endpoint behaves exactly like the stable one.
/// </remarks>
public sealed class ClaudeProvider : IAIProvider
{
    private readonly AnthropicClient _client;
    private readonly IUsageTracker _usageTracker;
    private readonly IToolRegistry _toolRegistry;
    private readonly IToolExecutor _toolExecutor;
    private readonly ILogger<ClaudeProvider> _logger;
    private readonly ClaudeOptions _options;
    private readonly ToolOptions _toolOptions;

    public ClaudeProvider(
        AnthropicClient client,
        IUsageTracker usageTracker,
        IToolRegistry toolRegistry,
        IToolExecutor toolExecutor,
        IOptions<ClaudeOptions> options,
        IOptions<ToolOptions> toolOptions,
        ILogger<ClaudeProvider> logger)
    {
        _client = client;
        _usageTracker = usageTracker;
        _toolRegistry = toolRegistry;
        _toolExecutor = toolExecutor;
        _logger = logger;
        _options = options.Value;
        _toolOptions = toolOptions.Value;
    }

    public async Task<AIResponse> GenerateAsync(
        AIRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Checked here rather than at startup, because everything else this process
        // serves works without a key. Checked at all, because an empty key otherwise
        // reaches Anthropic and comes back as a 401 whose message says nothing about
        // which setting is missing.
        if (!_options.IsConfigured)
        {
            throw new AIProviderException(
                "No Anthropic API key is configured, so this deployment cannot call " +
                "Claude. Set Claude__ApiKey in .env, an environment variable or a " +
                "secret manager. Everything that does not need the model — signing in, " +
                "the dashboard, memory, run history — works without it.",
                isRetryable: false);
        }

        var model = string.IsNullOrWhiteSpace(request.Model) ? _options.Model : request.Model;
        var maxTokens = request.MaxTokens ?? _options.MaxTokens;

        var allowedTools = request.AllowedTools ?? [];
        var tools = BuildTools(allowedTools);

        var messages = new List<BetaMessageParam>
        {
            new BetaUserMessageParam { Content = request.UserMessage },
        };

        var totalInputTokens = 0;
        var totalOutputTokens = 0;
        var toolCalls = 0;
        var modelCalls = 0;
        var servedBy = model;

        try
        {
            while (true)
            {
                var callStopwatch = Stopwatch.StartNew();

                var response = await _client.Beta.Messages.Create(
                    BuildParameters(model, maxTokens, request.SystemPrompt, messages, tools),
                    cancellationToken);

                callStopwatch.Stop();
                modelCalls++;

                var stopReason = ReadStopReason(response);
                var isRefusal = string.Equals(
                    stopReason, "refusal", StringComparison.OrdinalIgnoreCase);

                servedBy = response.Model?.ToString() ?? model;

                var inputTokens = (int)response.Usage.InputTokens;
                var outputTokens = (int)response.Usage.OutputTokens;

                totalInputTokens += inputTokens;
                totalOutputTokens += outputTokens;

                // One ledger row per model call: a tool-use loop is several billable
                // calls, and a single row would understate what the turn cost.
                await RecordUsageAsync(
                    request, servedBy, inputTokens, outputTokens,
                    (int)(response.Usage.CacheReadInputTokens ?? 0),
                    (int)(response.Usage.CacheCreationInputTokens ?? 0),
                    callStopwatch.Elapsed, success: !isRefusal, stopReason,
                    failureReason: isRefusal ? "refusal" : null, cancellationToken);

                if (isRefusal)
                {
                    _logger.LogWarning(
                        "Claude declined the request for agent {AgentName} on run {RunId}: {Response}",
                        request.AgentName ?? "(none)", request.RunId, response.StopDetails);

                    return new AIResponse(
                        string.Empty, totalInputTokens, totalOutputTokens, servedBy,
                        stopReason, IsRefusal: true, toolCalls, modelCalls);
                }

                var toolUses = CollectToolUses(response);

                if (toolUses.Count == 0)
                {
                    if (string.Equals(stopReason, "max_tokens", StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogWarning(
                            "Claude hit the {MaxTokens}-token output cap for agent {AgentName}; " +
                            "the reply is truncated.",
                            maxTokens, request.AgentName ?? "(none)");
                    }

                    return new AIResponse(
                        ExtractText(response), totalInputTokens, totalOutputTokens, servedBy,
                        stopReason, IsRefusal: false, toolCalls, modelCalls);
                }

                // The loop is the model deciding to call again, so it needs a ceiling.
                // Stopping here returns whatever text came with the tool request rather
                // than looping on.
                if (toolCalls + toolUses.Count > _toolOptions.MaxToolCallsPerTurn)
                {
                    _logger.LogWarning(
                        "Agent {AgentName} reached the {Limit}-tool-call ceiling on run {RunId}; " +
                        "stopping the tool loop.",
                        request.AgentName ?? "(none)", _toolOptions.MaxToolCallsPerTurn,
                        request.RunId);

                    return new AIResponse(
                        ExtractText(response), totalInputTokens, totalOutputTokens, servedBy,
                        StopReason: "tool_call_limit", IsRefusal: false, toolCalls, modelCalls);
                }

                // Every tool_use block must come back with a tool_result carrying the
                // same id, and all of them in ONE user message — splitting them teaches
                // the model to stop making parallel calls.
                var toolResults = new List<BetaContentBlockParam>();

                foreach (var toolUse in toolUses)
                {
                    var result = await _toolExecutor.ExecuteAsync(
                        new ToolInvocation(
                            ToolUseId: toolUse.ID,
                            ToolName: toolUse.Name,
                            InputJson: JsonSerializer.Serialize(toolUse.Input),
                            AllowedTools: allowedTools,
                            RunId: request.RunId,
                            AgentName: request.AgentName),
                        cancellationToken);

                    toolCalls++;

                    toolResults.Add(new BetaToolResultBlockParam
                    {
                        ToolUseID = result.ToolUseId,
                        Content = result.OutputJson,
                        // Told plainly, so the model can try something else instead of
                        // treating an error payload as data.
                        IsError = result.IsError,
                    });
                }

                messages.Add(new BetaAssistantMessageParam { Content = EchoContent(response) });
                messages.Add(new BetaUserMessageParam { Content = toolResults });
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await RecordFailureAsync(request, model, TimeSpan.Zero, "cancelled", CancellationToken.None);
            throw;
        }
        catch (AnthropicRateLimitException ex)
        {
            throw await FailAsync(request, model, ex, isRetryable: true, status: 429);
        }
        catch (AnthropicOverloadedException ex)
        {
            throw await FailAsync(request, model, ex, isRetryable: true, status: 529);
        }
        catch (AnthropicRequestTimeoutException ex)
        {
            throw await FailAsync(request, model, ex, isRetryable: true, status: 408);
        }
        catch (Anthropic5xxException ex)
        {
            throw await FailAsync(request, model, ex, isRetryable: true, status: 500);
        }
        catch (AnthropicIOException ex)
        {
            // Network fault before any response arrived.
            throw await FailAsync(request, model, ex, isRetryable: true, status: null);
        }
        catch (AnthropicUnauthorizedException ex)
        {
            throw await FailAsync(request, model, ex, isRetryable: false, status: 401);
        }
        catch (AnthropicNotFoundException ex)
        {
            // Usually an unknown model id.
            throw await FailAsync(request, model, ex, isRetryable: false, status: 404);
        }
        catch (Anthropic4xxException ex)
        {
            throw await FailAsync(request, model, ex, isRetryable: false, status: 400);
        }
        catch (AnthropicApiException ex)
        {
            throw await FailAsync(request, model, ex, isRetryable: false, status: null);
        }
    }

    private MessageCreateParams BuildParameters(
        string model,
        int maxTokens,
        string systemPrompt,
        List<BetaMessageParam> messages,
        List<BetaToolUnion>? tools)
    {
        // Server-side refusal fallback routes a declined request to a fallback model by
        // refusal category, inside the same call, so we never maintain a model list of
        // our own. Both fields are init-only, hence the conditionals here.
        var withFallback = _options.EnableRefusalFallback;

        return new MessageCreateParams
        {
            Model = model,
            MaxTokens = maxTokens,
            System = systemPrompt,
            Messages = messages,

            // Adaptive thinking: Claude decides when and how much to think. Depth is
            // controlled by effort, not a token budget — budgets are rejected on
            // current models.
            Thinking = new BetaThinkingConfigAdaptive(),
            OutputConfig = new BetaOutputConfig { Effort = ResolveEffort(_options.Effort) },

            // tool_choice is left at its default of auto. Forcing a tool returns 400 on
            // the current models, and the prompt is where an agent is steered anyway.
            Tools = tools,

            Betas = withFallback ? [AnthropicBeta.ServerSideFallback2026_07_01] : null,
            Fallbacks = withFallback ? new Default() : (BetaFallbacksParam?)null,
        };
    }

    /// <summary>
    /// Builds the tool list offered to the model, or null when the caller has none.
    /// </summary>
    private List<BetaToolUnion>? BuildTools(IReadOnlyList<string> allowedTools)
    {
        if (allowedTools.Count == 0)
        {
            return null;
        }

        var definitions = _toolRegistry.ResolveAll(allowedTools);

        if (definitions.Count == 0)
        {
            // The agent names tools this deployment does not have. Offering none is the
            // safe outcome; the executor would refuse a call to them anyway.
            return null;
        }

        return definitions
            .Select(definition => (BetaToolUnion)new BetaTool
            {
                Name = definition.Name,
                Description = definition.Description,
                InputSchema = BuildInputSchema(definition.InputSchema),
            })
            .ToList();
    }

    /// <summary>
    /// Converts a tool's JSON Schema into the SDK's typed schema.
    /// </summary>
    /// <remarks>
    /// Only <c>properties</c> and <c>required</c> cross over, which is what the typed
    /// shape carries. The rest of the schema — <c>additionalProperties: false</c>,
    /// string lengths, formats — is enforced by this application's own validator before
    /// a tool runs, so a malformed call comes back to the model as a readable
    /// <c>tool_result</c> error it can correct, rather than depending on the API to
    /// police our contract.
    /// </remarks>
    private static InputSchema BuildInputSchema(string schemaJson)
    {
        using var document = JsonDocument.Parse(schemaJson);
        var root = document.RootElement;

        var properties = new Dictionary<string, JsonElement>();

        if (root.TryGetProperty("properties", out var declared)
            && declared.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in declared.EnumerateObject())
            {
                // Cloned: a JsonElement does not outlive the document it came from.
                properties[property.Name] = property.Value.Clone();
            }
        }

        List<string>? required = null;

        if (root.TryGetProperty("required", out var requiredNames)
            && requiredNames.ValueKind == JsonValueKind.Array)
        {
            required = requiredNames.EnumerateArray()
                .Where(name => name.ValueKind == JsonValueKind.String)
                .Select(name => name.GetString()!)
                .ToList();
        }

        return new InputSchema
        {
            Properties = properties,
            Required = required,
        };
    }

    /// <summary>
    /// Reads the stop reason as a bare string.
    /// </summary>
    /// <remarks>
    /// <c>StopReason.ToString()</c> returns the JSON form — <c>"end_turn"</c> including
    /// the quotes — so comparing it against <c>"refusal"</c> or <c>"max_tokens"</c>
    /// never matches. That failure is silent in the worst way: a refusal would read as
    /// an ordinary answer that happens to be empty. The quotes are stripped as a
    /// belt-and-braces measure in case a future SDK version changes which form it
    /// returns.
    /// </remarks>
    private static string? ReadStopReason(BetaMessage response)
    {
        var raw = response.StopReason?.ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return raw.Trim('"');
    }

    private static List<BetaToolUseBlock> CollectToolUses(BetaMessage response)
    {
        var toolUses = new List<BetaToolUseBlock>();

        foreach (var block in response.Content)
        {
            if (block.TryPickToolUse(out BetaToolUseBlock? toolUse) && toolUse is not null)
            {
                toolUses.Add(toolUse);
            }
        }

        return toolUses;
    }

    /// <summary>
    /// Rebuilds the assistant turn so it can be sent back with the tool results.
    /// </summary>
    /// <remarks>
    /// There is no <c>ToParam()</c> helper in this SDK: each response block has to be
    /// reconstructed as its param counterpart. A thinking block's signature must be
    /// copied unchanged — the API rejects a tampered one.
    /// </remarks>
    private static List<BetaContentBlockParam> EchoContent(BetaMessage response)
    {
        var echoed = new List<BetaContentBlockParam>();

        foreach (var block in response.Content)
        {
            if (block.TryPickText(out BetaTextBlock? text) && text is not null)
            {
                echoed.Add(new BetaTextBlockParam { Text = text.Text });
            }
            else if (block.TryPickThinking(out BetaThinkingBlock? thinking) && thinking is not null)
            {
                echoed.Add(new BetaThinkingBlockParam
                {
                    Thinking = thinking.Thinking,
                    Signature = thinking.Signature,
                });
            }
            else if (block.TryPickRedactedThinking(out BetaRedactedThinkingBlock? redacted)
                     && redacted is not null)
            {
                echoed.Add(new BetaRedactedThinkingBlockParam { Data = redacted.Data });
            }
            else if (block.TryPickToolUse(out BetaToolUseBlock? toolUse) && toolUse is not null)
            {
                echoed.Add(new BetaToolUseBlockParam
                {
                    ID = toolUse.ID,
                    Name = toolUse.Name,
                    Input = toolUse.Input,
                });
            }
        }

        return echoed;
    }

    private static string ExtractText(BetaMessage response)
    {
        var parts = new List<string>();

        foreach (var block in response.Content)
        {
            // Thinking blocks are skipped: they are reasoning, not the answer, and are
            // empty unless display is opted into.
            if (block.TryPickText(out BetaTextBlock? text) && text is not null)
            {
                parts.Add(text.Text);
            }
        }

        return string.Join("\n", parts);
    }

    private static Effort ResolveEffort(string effort) => effort.ToLowerInvariant() switch
    {
        "low" => Effort.Low,
        "medium" => Effort.Medium,
        "high" => Effort.High,
        "xhigh" => Effort.Xhigh,
        "max" => Effort.Max,

        // Unreachable: options are validated at startup. Throwing rather than
        // defaulting means a future caller that bypasses validation fails loudly
        // instead of quietly running at the wrong cost and quality level.
        _ => throw new ArgumentOutOfRangeException(
            nameof(effort), effort, "Unsupported effort level."),
    };

    private async Task<AIProviderException> FailAsync(
        AIRequest request,
        string model,
        Exception ex,
        bool isRetryable,
        int? status)
    {
        _logger.LogError(
            ex,
            "Claude call failed for agent {AgentName} on run {RunId} (retryable: {IsRetryable}).",
            request.AgentName ?? "(none)", request.RunId, isRetryable);

        await RecordFailureAsync(
            request, model, TimeSpan.Zero, ex.GetType().Name, CancellationToken.None);

        return new AIProviderException(
            $"Claude call failed: {ex.Message}", isRetryable, status, ex.GetType().Name, ex);
    }

    private Task RecordFailureAsync(
        AIRequest request,
        string model,
        TimeSpan duration,
        string failureReason,
        CancellationToken cancellationToken) =>
        RecordUsageAsync(
            request, model, inputTokens: 0, outputTokens: 0, cacheRead: 0, cacheCreation: 0,
            duration, success: false, stopReason: null, failureReason, cancellationToken);

    private async Task RecordUsageAsync(
        AIRequest request,
        string model,
        int inputTokens,
        int outputTokens,
        int cacheRead,
        int cacheCreation,
        TimeSpan duration,
        bool success,
        string? stopReason,
        string? failureReason,
        CancellationToken cancellationToken)
    {
        var entry = new UsageEntry(
            Model: model,
            InputTokens: inputTokens,
            OutputTokens: outputTokens,
            Duration: duration,
            Success: success,
            RunId: request.RunId,
            AgentName: request.AgentName,
            CacheReadInputTokens: cacheRead,
            CacheCreationInputTokens: cacheCreation,
            EstimatedCostUsd: ModelPricing.EstimateCostUsd(
                model, inputTokens, outputTokens, cacheRead, cacheCreation),
            StopReason: stopReason,
            FailureReason: failureReason);

        try
        {
            await _usageTracker.RecordAsync(entry, cancellationToken);
        }
        catch (Exception ex)
        {
            // Losing a usage record must never fail the user's request, but it must
            // never pass silently either.
            _logger.LogError(ex, "Failed to record usage for model {Model}.", model);
        }
    }
}
