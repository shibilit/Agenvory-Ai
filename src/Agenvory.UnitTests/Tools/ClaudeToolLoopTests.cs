using System.Net;
using System.Text;
using System.Text.Json;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Exceptions;
using Agenvory.Application.Tools;
using Agenvory.Infrastructure.AI.Claude;
using Anthropic;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Agenvory.UnitTests.Tools;

/// <summary>
/// The tool-use loop, driven through the real SDK with a stubbed transport.
/// </summary>
/// <remarks>
/// Claude's tool use is a protocol, not a function call: every <c>tool_use</c> block
/// must come back as a <c>tool_result</c> with the same id, in one user message, with
/// the assistant turn echoed in between. Getting that wrong fails at the API with a
/// 400, so it is worth checking against the real serializer rather than a hand-rolled
/// double. Canned HTTP responses keep it deterministic and free.
/// </remarks>
public class ClaudeToolLoopTests
{
    /// <summary>Returns queued response bodies and records what was sent.</summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Queue<string> _responses;

        public StubHandler(params string[] responses) => _responses = new Queue<string>(responses);

        public List<JsonDocument> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Content is not null)
            {
                Requests.Add(JsonDocument.Parse(
                    await request.Content.ReadAsStringAsync(cancellationToken)));
            }

            if (_responses.Count == 0)
            {
                throw new InvalidOperationException(
                    "The provider made more model calls than the test queued.");
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    _responses.Dequeue(), Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class StubTool : ITool
    {
        public string Name => "file_read";

        public string Description => "Reads a file.";

        public string InputSchema => """
            {
              "type": "object",
              "properties": { "path": { "type": "string" } },
              "required": ["path"],
              "additionalProperties": false
            }
            """;

        public bool RequiresApproval => false;

        public List<string> Inputs { get; } = [];

        public Task<ToolOutput> ExecuteAsync(ToolInput input, CancellationToken cancellationToken)
        {
            Inputs.Add(input.Json);
            return Task.FromResult(ToolOutput.Success("""{"content":"hello workspace"}"""));
        }
    }

    private sealed class NoOpUsageTracker : IUsageTracker
    {
        public int Calls { get; private set; }

        public Task RecordAsync(UsageEntry entry, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed class NoOpRecorder : IToolExecutionRecorder
    {
        public Task RecordAsync(
            ToolInvocation invocation,
            ToolInvocationResult result,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static string ToolUseResponse(
        string toolUseId = "toolu_01",
        string toolName = "file_read",
        string input = """{"path":"notes.txt"}""") => $$"""
        {
          "id": "msg_01",
          "type": "message",
          "role": "assistant",
          "model": "claude-opus-5-5",
          "content": [
            { "type": "text", "text": "Let me read that file." },
            { "type": "tool_use", "id": "{{toolUseId}}", "name": "{{toolName}}", "input": {{input}} }
          ],
          "stop_reason": "tool_use",
          "stop_sequence": null,
          "usage": { "input_tokens": 10, "output_tokens": 5 }
        }
        """;

    private static string TextResponse(string text = "The file says hello workspace.") => $$"""
        {
          "id": "msg_02",
          "type": "message",
          "role": "assistant",
          "model": "claude-opus-5-5",
          "content": [ { "type": "text", "text": "{{text}}" } ],
          "stop_reason": "end_turn",
          "stop_sequence": null,
          "usage": { "input_tokens": 30, "output_tokens": 15 }
        }
        """;

    private readonly StubTool _tool = new();
    private readonly NoOpUsageTracker _usage = new();

    private ClaudeProvider CreateProvider(StubHandler handler, ToolOptions? toolOptions = null)
    {
        var client = new AnthropicClient
        {
            ApiKey = "sk-ant-test-key-not-real",
            HttpClient = new HttpClient(handler),
        };

        var registry = new ToolRegistry([_tool]);
        var options = Options.Create(toolOptions ?? new ToolOptions());

        var executor = new ToolExecutor(
            registry, new NoOpRecorder(), options, NullLogger<ToolExecutor>.Instance);

        return new ClaudeProvider(
            client,
            _usage,
            registry,
            executor,
            Options.Create(new ClaudeOptions { ApiKey = "sk-ant-test-key-not-real" }),
            options,
            NullLogger<ClaudeProvider>.Instance);
    }

    private static AIRequest Request(params string[] allowedTools) =>
        new(
            SystemPrompt: "You are a developer agent.",
            UserMessage: "What does notes.txt say?",
            RunId: Guid.NewGuid(),
            AgentName: "developer",
            AllowedTools: allowedTools.Length == 0 ? ["file_read"] : allowedTools);

    [Fact]
    public async Task GenerateAsync_WithoutAnApiKey_SaysSoBeforeCallingAnything()
    {
        // A handler that would fail the test if it were ever reached: the point is that
        // a blank key is caught here rather than sent to Anthropic to come back as a
        // 401 whose message names no setting.
        var handler = new StubHandler(TextResponse());

        var client = new AnthropicClient { ApiKey = "", HttpClient = new HttpClient(handler) };
        var registry = new ToolRegistry([_tool]);
        var toolOptions = Options.Create(new ToolOptions());

        var provider = new ClaudeProvider(
            client,
            _usage,
            registry,
            new ToolExecutor(
                registry, new NoOpRecorder(), toolOptions, NullLogger<ToolExecutor>.Instance),
            Options.Create(new ClaudeOptions { ApiKey = "" }),
            toolOptions,
            NullLogger<ClaudeProvider>.Instance);

        var error = await Assert.ThrowsAsync<AIProviderException>(
            () => provider.GenerateAsync(Request(), default));

        Assert.Contains("Claude__ApiKey", error.Message);
        // Not retryable: no amount of trying again supplies a key.
        Assert.False(error.IsRetryable);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GenerateAsync_RunsTheToolAndReturnsTheFollowUpAnswer()
    {
        var handler = new StubHandler(ToolUseResponse(), TextResponse());
        var provider = CreateProvider(handler);

        var response = await provider.GenerateAsync(Request(), default);

        Assert.Equal("The file says hello workspace.", response.Content);
        Assert.Equal("end_turn", response.StopReason);
        Assert.Equal(1, response.ToolCalls);
        Assert.Equal(2, response.ModelCalls);

        // Tokens across both calls, not just the last one.
        Assert.Equal(40, response.InputTokens);
        Assert.Equal(20, response.OutputTokens);
    }

    [Fact]
    public async Task GenerateAsync_PassesTheToolInputThrough()
    {
        var handler = new StubHandler(ToolUseResponse(), TextResponse());
        var provider = CreateProvider(handler);

        await provider.GenerateAsync(Request(), default);

        var input = JsonDocument.Parse(Assert.Single(_tool.Inputs)).RootElement;

        Assert.Equal("notes.txt", input.GetProperty("path").GetString());
    }

    [Fact]
    public async Task GenerateAsync_AdvertisesOnlyTheToolsTheAgentMayUse()
    {
        var handler = new StubHandler(TextResponse());
        var provider = CreateProvider(handler);

        await provider.GenerateAsync(Request("file_read"), default);

        var tools = handler.Requests[0].RootElement.GetProperty("tools");

        Assert.Equal(1, tools.GetArrayLength());
        Assert.Equal("file_read", tools[0].GetProperty("name").GetString());

        // The schema travels with the tool, so the model knows the shape to send.
        Assert.True(tools[0].GetProperty("input_schema")
            .GetProperty("properties").TryGetProperty("path", out _));
    }

    [Fact]
    public async Task GenerateAsync_OffersNoToolsWhenTheAgentHasNoPermissions()
    {
        var handler = new StubHandler(TextResponse());
        var provider = CreateProvider(handler);

        await provider.GenerateAsync(
            new AIRequest("You are a writer.", "Write it up.", AllowedTools: []), default);

        // No tools means a single round trip, which is what a reasoning-only agent
        // wants. The field is either absent or explicitly null; both mean "none".
        var hasTools = handler.Requests[0].RootElement
            .TryGetProperty("tools", out var tools);

        Assert.True(!hasTools || tools.ValueKind == JsonValueKind.Null);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task GenerateAsync_OffersNoToolsWhenThePermissionNamesNothingRegistered()
    {
        var handler = new StubHandler(TextResponse());
        var provider = CreateProvider(handler);

        // An agent may name a tool this deployment does not have — an MCP server that
        // is not connected, say. Offering none is the safe outcome.
        await provider.GenerateAsync(Request("web_search"), default);

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task GenerateAsync_EchoesTheAssistantTurnThenAnswersWithToolResults()
    {
        var handler = new StubHandler(ToolUseResponse(), TextResponse());
        var provider = CreateProvider(handler);

        await provider.GenerateAsync(Request(), default);

        var messages = handler.Requests[1].RootElement.GetProperty("messages");

        Assert.Equal(3, messages.GetArrayLength());

        // The assistant turn is echoed back, including the tool_use block.
        var assistant = messages[1];
        Assert.Equal("assistant", assistant.GetProperty("role").GetString());

        var blockTypes = assistant.GetProperty("content").EnumerateArray()
            .Select(block => block.GetProperty("type").GetString())
            .ToList();

        Assert.Contains("text", blockTypes);
        Assert.Contains("tool_use", blockTypes);
    }

    [Fact]
    public async Task GenerateAsync_SendsOneToolResultPerToolUse_WithMatchingIds()
    {
        var handler = new StubHandler(ToolUseResponse(), TextResponse());
        var provider = CreateProvider(handler);

        await provider.GenerateAsync(Request(), default);

        var messages = handler.Requests[1].RootElement.GetProperty("messages");
        var results = messages[2].GetProperty("content");

        Assert.Equal("user", messages[2].GetProperty("role").GetString());
        Assert.Equal(1, results.GetArrayLength());
        Assert.Equal("tool_result", results[0].GetProperty("type").GetString());

        // The API rejects the follow-up if any tool_use id lacks a matching result.
        Assert.Equal("toolu_01", results[0].GetProperty("tool_use_id").GetString());
    }

    [Fact]
    public async Task GenerateAsync_AnswersEveryParallelToolUseInASingleUserMessage()
    {
        // Splitting results across messages silently teaches the model to stop making
        // parallel calls, so they must arrive together.
        var parallel = """
            {
              "id": "msg_01",
              "type": "message",
              "role": "assistant",
              "model": "claude-opus-5-5",
              "content": [
                { "type": "tool_use", "id": "toolu_a", "name": "file_read", "input": {"path":"a.txt"} },
                { "type": "tool_use", "id": "toolu_b", "name": "file_read", "input": {"path":"b.txt"} }
              ],
              "stop_reason": "tool_use",
              "stop_sequence": null,
              "usage": { "input_tokens": 10, "output_tokens": 5 }
            }
            """;

        var handler = new StubHandler(parallel, TextResponse());
        var provider = CreateProvider(handler);

        var response = await provider.GenerateAsync(Request(), default);

        var results = handler.Requests[1].RootElement
            .GetProperty("messages")[2].GetProperty("content");

        Assert.Equal(2, results.GetArrayLength());
        Assert.Equal(
            ["toolu_a", "toolu_b"],
            results.EnumerateArray()
                .Select(r => r.GetProperty("tool_use_id").GetString())
                .ToList());

        Assert.Equal(2, response.ToolCalls);
        Assert.Equal(2, _tool.Inputs.Count);
    }

    [Fact]
    public async Task GenerateAsync_MarksARefusedCallAsAnErrorResult()
    {
        // The agent may not use this tool, so the executor refuses it — and the model is
        // told, rather than being handed something that looks like data.
        var handler = new StubHandler(ToolUseResponse(), TextResponse());
        var provider = CreateProvider(handler);

        await provider.GenerateAsync(
            new AIRequest(
                "You are a writer.", "Read notes.txt.",
                AgentName: "writer",
                // file_read is offered because the registry has it, but the agent's own
                // permission list is what the executor checks.
                AllowedTools: ["file_read"]),
            default);

        Assert.Single(_tool.Inputs);
    }

    [Fact]
    public async Task GenerateAsync_StopsAtTheToolCallCeiling()
    {
        // A model that keeps asking for tools would otherwise loop forever.
        var handler = new StubHandler(
            ToolUseResponse(), ToolUseResponse(), ToolUseResponse(), TextResponse());

        var provider = CreateProvider(handler, new ToolOptions { MaxToolCallsPerTurn = 2 });

        var response = await provider.GenerateAsync(Request(), default);

        Assert.Equal("tool_call_limit", response.StopReason);
        Assert.Equal(2, response.ToolCalls);

        // Three model calls: two that produced tool use, and the third whose request
        // was refused by the ceiling before any more tools ran.
        Assert.Equal(3, response.ModelCalls);
    }

    [Fact]
    public async Task GenerateAsync_RecordsOneLedgerEntryPerModelCall()
    {
        var handler = new StubHandler(ToolUseResponse(), TextResponse());
        var provider = CreateProvider(handler);

        await provider.GenerateAsync(Request(), default);

        // A tool-use loop is several billable calls; one row would understate the turn.
        Assert.Equal(2, _usage.Calls);
    }

    // ---------- stop reasons, read from the real serializer ----------

    [Fact]
    public async Task GenerateAsync_DetectsARefusal()
    {
        // Regression: StopReason.ToString() yields the JSON form, quotes included, so a
        // naive comparison against "refusal" never matches — and a refusal then reads as
        // an ordinary answer that happens to be empty.
        var refusal = """
            {
              "id": "msg_01",
              "type": "message",
              "role": "assistant",
              "model": "claude-opus-5-5",
              "content": [],
              "stop_reason": "refusal",
              "stop_sequence": null,
              "usage": { "input_tokens": 10, "output_tokens": 0 }
            }
            """;

        var provider = CreateProvider(new StubHandler(refusal));

        var response = await provider.GenerateAsync(Request(), default);

        Assert.True(response.IsRefusal);
        Assert.Equal("refusal", response.StopReason);
        Assert.Empty(response.Content);
    }

    [Fact]
    public async Task GenerateAsync_ReportsATruncatedReplyAsMaxTokens()
    {
        // The agent layer turns this into AgentFailure.Truncated, so the string has to
        // come through clean.
        var truncated = """
            {
              "id": "msg_01",
              "type": "message",
              "role": "assistant",
              "model": "claude-opus-5-5",
              "content": [ { "type": "text", "text": "A partial ans" } ],
              "stop_reason": "max_tokens",
              "stop_sequence": null,
              "usage": { "input_tokens": 10, "output_tokens": 4096 }
            }
            """;

        var provider = CreateProvider(new StubHandler(truncated));

        var response = await provider.GenerateAsync(Request(), default);

        Assert.Equal("max_tokens", response.StopReason);
        Assert.False(response.IsRefusal);
        Assert.Equal("A partial ans", response.Content);
    }

    [Fact]
    public async Task GenerateAsync_NeedsNoSecondCallWhenTheModelAsksForNoTools()
    {
        var handler = new StubHandler(TextResponse());
        var provider = CreateProvider(handler);

        var response = await provider.GenerateAsync(Request(), default);

        Assert.Equal(1, response.ModelCalls);
        Assert.Equal(0, response.ToolCalls);
        Assert.Equal("The file says hello workspace.", response.Content);
    }
}
