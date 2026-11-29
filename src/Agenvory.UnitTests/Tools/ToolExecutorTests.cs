using Agenvory.Application.Tools;
using Agenvory.Domain.Enums;
using Agenvory.Application.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Agenvory.UnitTests.Tools;

/// <summary>
/// The gate every tool call passes through. These are the checks that stand between a
/// model's request and something actually happening.
/// </summary>
public class ToolExecutorTests
{
    private readonly RecordingToolRecorder _recorder = new();

    /// <summary>A tool with a schema strict enough to test validation against.</summary>
    private sealed class EchoTool : ITool
    {
        public EchoTool(string name = "echo", bool requiresApproval = false)
        {
            Name = name;
            RequiresApproval = requiresApproval;
        }

        public string Name { get; }

        public string Description => "Echoes a message back.";

        public string InputSchema => """
            {
              "type": "object",
              "properties": {
                "message": { "type": "string", "minLength": 1 },
                "count": { "type": "integer", "minimum": 1 }
              },
              "required": ["message"],
              "additionalProperties": false
            }
            """;

        public bool RequiresApproval { get; }

        public int CallCount { get; private set; }

        public string? LastInput { get; private set; }

        public Func<ToolInput, CancellationToken, Task<ToolOutput>>? Behaviour { get; set; }

        public async Task<ToolOutput> ExecuteAsync(ToolInput input, CancellationToken cancellationToken)
        {
            CallCount++;
            LastInput = input.Json;

            if (Behaviour is not null)
            {
                return await Behaviour(input, cancellationToken);
            }

            return ToolOutput.Success("""{"echoed":true}""");
        }
    }

    private sealed class RecordingToolRecorder : IToolExecutionRecorder
    {
        public List<(ToolInvocation Invocation, ToolInvocationResult Result)> Records { get; } = [];

        public Exception? ThrowOnRecord { get; set; }

        public Task RecordAsync(
            ToolInvocation invocation,
            ToolInvocationResult result,
            CancellationToken cancellationToken)
        {
            if (ThrowOnRecord is not null)
            {
                throw ThrowOnRecord;
            }

            Records.Add((invocation, result));
            return Task.CompletedTask;
        }
    }

    private readonly RecordingApprovalService _approvals = new();

    private ToolExecutor CreateExecutor(ITool tool, ToolOptions? options = null) =>
        new(
            new ToolRegistry([tool]),
            _recorder,
            Options.Create(options ?? new ToolOptions()),
            NullLogger<ToolExecutor>.Instance,
            _approvals);

    /// <summary>Captures what reached the approvals queue, and can fail on demand.</summary>
    private sealed class RecordingApprovalService : IApprovalService
    {
        public List<NewApprovalRequest> Requested { get; } = [];

        public Exception? Throw { get; set; }

        public Task<ApprovalRequest?> RequestAsync(
            NewApprovalRequest request, CancellationToken cancellationToken)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            Requested.Add(request);

            return Task.FromResult<ApprovalRequest?>(new ApprovalRequest(
                Guid.NewGuid(), request.RunId, request.ActionDescription,
                request.ActionPayload, ApprovalStatus.Pending, null, null, null,
                DateTimeOffset.UtcNow));
        }

        public Task<IReadOnlyList<ApprovalRequest>> ListAsync(
            ApprovalStatus? status, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ApprovalRequest>>([]);

        public Task<ApprovalRequest?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<ApprovalRequest?>(null);

        public Task<ApprovalRequest?> DecideAsync(
            Guid id, bool approved, Guid? decidedBy, string? note,
            CancellationToken cancellationToken) =>
            Task.FromResult<ApprovalRequest?>(null);
    }

    private static ToolInvocation Invocation(
        string toolName = "echo",
        string input = """{"message":"hi"}""",
        params string[] allowed) =>
        new(
            ToolUseId: "toolu_1",
            ToolName: toolName,
            InputJson: input,
            AllowedTools: allowed.Length == 0 ? ["echo"] : allowed,
            RunId: Guid.NewGuid(),
            AgentName: "developer");

    // ---------- permission ----------

    [Fact]
    public async Task ExecuteAsync_RefusesAToolTheAgentHasNoPermissionFor()
    {
        var tool = new EchoTool();
        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(
            Invocation(allowed: ["file_read"]), default);

        Assert.True(result.Denied);
        Assert.True(result.IsError);
        Assert.Contains("does not have permission", result.FailureReason);

        // The gate comes before execution, not after.
        Assert.Equal(0, tool.CallCount);
    }

    [Fact]
    public async Task ExecuteAsync_MatchesPermissionWithoutRegardToCasing()
    {
        var tool = new EchoTool();
        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(Invocation(allowed: ["ECHO"]), default);

        Assert.False(result.Denied);
        Assert.Equal(1, tool.CallCount);
    }

    [Fact]
    public async Task ExecuteAsync_RefusesAToolThatIsNotRegistered()
    {
        var executor = CreateExecutor(new EchoTool());

        var result = await executor.ExecuteAsync(
            Invocation(toolName: "rm_rf", allowed: ["rm_rf"]), default);

        // Permission alone is not enough — the tool also has to exist.
        Assert.True(result.Denied);
        Assert.Contains("No tool named 'rm_rf'", result.FailureReason);
    }

    [Fact]
    public async Task ExecuteAsync_RefusesAToolThatNeedsApproval()
    {
        var tool = new EchoTool(requiresApproval: true);
        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(Invocation(), default);

        Assert.True(result.Denied);
        Assert.Contains("needs a person to approve it", result.FailureReason);
        Assert.Equal(0, tool.CallCount);
    }

    [Fact]
    public async Task ExecuteAsync_QueuesARefusedApprovalGatedCallWithItsInput()
    {
        var executor = CreateExecutor(new EchoTool(requiresApproval: true));

        await executor.ExecuteAsync(
            Invocation(input: """{"message":"send the notice"}"""), default);

        var queued = Assert.Single(_approvals.Requested);

        Assert.Equal("echo", queued.ToolName);
        Assert.Equal("developer", queued.AgentName);
        // The input the model actually asked for. An operator deciding whether this
        // should have been allowed cannot do it from the tool name alone.
        Assert.Contains("send the notice", queued.ActionPayload);
    }

    [Fact]
    public async Task ExecuteAsync_TellsTheModelTheCallWillNotBeRetried()
    {
        var executor = CreateExecutor(new EchoTool(requiresApproval: true));

        var result = await executor.ExecuteAsync(Invocation(), default);

        // Nothing comes back to run this later, so a model told only "ask a human"
        // would sit waiting for something that is not coming. It has to be told to
        // carry on without the tool.
        Assert.Contains("not be retried", result.FailureReason);
    }

    [Fact]
    public async Task ExecuteAsync_StillRefuses_WhenTheQueueCannotBeWritten()
    {
        _approvals.Throw = new InvalidOperationException("the database is unreachable");
        var tool = new EchoTool(requiresApproval: true);
        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(Invocation(), default);

        // The refusal is the safety property; the queue entry is a convenience. Losing
        // the row must not turn into running the tool, nor into a different error.
        Assert.True(result.Denied);
        Assert.Equal(0, tool.CallCount);
    }

    [Fact]
    public async Task ExecuteAsync_QueuesNothingForACallThatBelongsToNoRun()
    {
        var executor = CreateExecutor(new EchoTool(requiresApproval: true));

        var result = await executor.ExecuteAsync(
            new ToolInvocation(
                ToolUseId: "toolu_1",
                ToolName: "echo",
                InputJson: """{"message":"hi"}""",
                AllowedTools: ["echo"],
                RunId: null,
                AgentName: "developer"),
            default);

        // The playground and the completion endpoint call tools outside any run. There
        // is nothing for an operator to approve in a call that belongs to no run, and a
        // queue full of them would bury the ones that matter.
        Assert.True(result.Denied);
        Assert.Empty(_approvals.Requested);
    }

    [Fact]
    public async Task ExecuteAsync_QueuesNothingWhenApprovalGatingIsTurnedOff()
    {
        var executor = CreateExecutor(
            new EchoTool(requiresApproval: true),
            new ToolOptions { AllowUnapprovedSensitiveTools = true });

        await executor.ExecuteAsync(Invocation(), default);

        // The tool ran. There is no decision outstanding, so nothing should be sitting
        // in the queue implying there is.
        Assert.Empty(_approvals.Requested);
    }

    [Fact]
    public async Task ExecuteAsync_RunsAnApprovalGatedToolOnlyWhenExplicitlyAllowed()
    {
        var tool = new EchoTool(requiresApproval: true);
        var executor = CreateExecutor(
            tool, new ToolOptions { AllowUnapprovedSensitiveTools = true });

        var result = await executor.ExecuteAsync(Invocation(), default);

        Assert.False(result.Denied);
        Assert.Equal(1, tool.CallCount);
    }

    // ---------- input validation ----------

    [Fact]
    public async Task ExecuteAsync_AcceptsInputThatMatchesTheSchema()
    {
        var tool = new EchoTool();
        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(
            Invocation(input: """{"message":"hi","count":2}"""), default);

        Assert.False(result.IsError);
        Assert.Equal("""{"echoed":true}""", result.OutputJson);
    }

    [Fact]
    public async Task ExecuteAsync_RefusesInputMissingARequiredField()
    {
        var tool = new EchoTool();
        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(Invocation(input: """{"count":2}"""), default);

        Assert.True(result.Denied);
        Assert.Contains("does not match the schema", result.FailureReason);
        Assert.Equal(0, tool.CallCount);
    }

    [Fact]
    public async Task ExecuteAsync_RefusesInputWithTheWrongType()
    {
        var executor = CreateExecutor(new EchoTool());

        var result = await executor.ExecuteAsync(
            Invocation(input: """{"message":"hi","count":"two"}"""), default);

        Assert.True(result.Denied);
    }

    [Fact]
    public async Task ExecuteAsync_RefusesAnUndeclaredProperty()
    {
        var executor = CreateExecutor(new EchoTool());

        // additionalProperties: false is enforced here, not by the API — which is why
        // the schema travels with the tool.
        var result = await executor.ExecuteAsync(
            Invocation(input: """{"message":"hi","shell":"rm -rf /"}"""), default);

        Assert.True(result.Denied);
    }

    [Fact]
    public async Task ExecuteAsync_RefusesInputThatIsNotJson()
    {
        var executor = CreateExecutor(new EchoTool());

        var result = await executor.ExecuteAsync(Invocation(input: "not json at all"), default);

        Assert.True(result.Denied);
        Assert.Contains("not valid JSON", result.FailureReason);
    }

    [Fact]
    public async Task ExecuteAsync_TreatsNoInputAsAnEmptyObject()
    {
        var executor = CreateExecutor(new EchoTool());

        // An empty object still fails the required check, which is the point: it is
        // validated, not waved through.
        var result = await executor.ExecuteAsync(Invocation(input: ""), default);

        Assert.True(result.Denied);
        Assert.Contains("does not match the schema", result.FailureReason);
    }

    [Fact]
    public async Task ExecuteAsync_NamesThePathThatFailedValidation()
    {
        var executor = CreateExecutor(new EchoTool());

        var result = await executor.ExecuteAsync(
            Invocation(input: """{"message":""}"""), default);

        // The message goes back to the model as a tool_result, so it has to say what to
        // fix rather than just "invalid".
        Assert.Contains("message", result.FailureReason);
    }

    // ---------- execution ----------

    [Fact]
    public async Task ExecuteAsync_PassesTheRunAndAgentThroughToTheTool()
    {
        var tool = new EchoTool();
        ToolInput? seen = null;
        tool.Behaviour = (input, _) =>
        {
            seen = input;
            return Task.FromResult(ToolOutput.Success("{}"));
        };

        var executor = CreateExecutor(tool);
        var invocation = Invocation();

        await executor.ExecuteAsync(invocation, default);

        Assert.Equal(invocation.RunId, seen!.RunId);
        Assert.Equal("developer", seen.AgentName);
    }

    [Fact]
    public async Task ExecuteAsync_ReportsAToolThatThrew_WithoutLettingItEscape()
    {
        var tool = new EchoTool
        {
            Behaviour = (_, _) => throw new InvalidOperationException("disk on fire"),
        };

        var executor = CreateExecutor(tool);

        // A tool throwing must not kill the run; the model is told so it can try
        // something else.
        var result = await executor.ExecuteAsync(Invocation(), default);

        Assert.True(result.IsError);
        Assert.False(result.Denied);
        Assert.Contains("disk on fire", result.FailureReason);
    }

    [Fact]
    public async Task ExecuteAsync_CutsOffAToolThatIgnoresItsCancellationToken()
    {
        // Deliberately uncooperative: it never observes the token. A timeout a tool can
        // ignore is not a bound, and third-party or MCP tools cannot be trusted to
        // cooperate.
        var tool = new EchoTool
        {
            Behaviour = async (_, _) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(30), CancellationToken.None);
                return ToolOutput.Success("{}");
            },
        };

        var executor = CreateExecutor(tool, new ToolOptions { ToolTimeoutSeconds = 1 });

        var result = await executor.ExecuteAsync(Invocation(), default);

        Assert.True(result.IsError);
        Assert.Contains("exceeded its 1s limit", result.FailureReason);
    }

    [Fact]
    public async Task ExecuteAsync_ReportsACooperativeToolThatOverranItsTimeLimit()
    {
        var tool = new EchoTool
        {
            Behaviour = async (_, token) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(30), token);
                return ToolOutput.Success("{}");
            },
        };

        var executor = CreateExecutor(tool, new ToolOptions { ToolTimeoutSeconds = 1 });

        var result = await executor.ExecuteAsync(Invocation(), default);

        Assert.True(result.IsError);
        Assert.Contains("exceeded its 1s limit", result.FailureReason);
    }

    [Fact]
    public async Task ExecuteAsync_PropagatesCancellationOfTheRun()
    {
        var tool = new EchoTool
        {
            Behaviour = async (_, token) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(30), token);
                return ToolOutput.Success("{}");
            },
        };

        var executor = CreateExecutor(tool);
        using var cancellation = new CancellationTokenSource();

        var execution = executor.ExecuteAsync(Invocation(), cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
    }

    [Fact]
    public async Task ExecuteAsync_PassesAToolsOwnFailureThrough()
    {
        var tool = new EchoTool
        {
            Behaviour = (_, _) => Task.FromResult(ToolOutput.Failure("no such file")),
        };

        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(Invocation(), default);

        Assert.True(result.IsError);
        Assert.False(result.Denied);
        Assert.Equal("no such file", result.FailureReason);
    }

    [Fact]
    public async Task ExecuteAsync_TruncatesAnOversizedResult_AndSaysSo()
    {
        var tool = new EchoTool
        {
            Behaviour = (_, _) => Task.FromResult(ToolOutput.Success(new string('x', 5_000))),
        };

        var executor = CreateExecutor(tool, new ToolOptions { MaxOutputCharacters = 1_000 });

        var result = await executor.ExecuteAsync(Invocation(), default);

        // A huge payload would otherwise eat the context window and the token budget.
        Assert.Contains("\"truncated\":true", result.OutputJson);
        Assert.Contains("\"limit\":1000", result.OutputJson);
    }

    // ---------- the audit trail ----------

    [Fact]
    public async Task ExecuteAsync_RecordsASuccessfulCall()
    {
        var executor = CreateExecutor(new EchoTool());

        await executor.ExecuteAsync(Invocation(), default);

        var (invocation, result) = Assert.Single(_recorder.Records);
        Assert.Equal("echo", invocation.ToolName);
        Assert.False(result.IsError);
    }

    [Fact]
    public async Task ExecuteAsync_RecordsARefusedCall()
    {
        var executor = CreateExecutor(new EchoTool());

        await executor.ExecuteAsync(Invocation(allowed: ["file_read"]), default);

        // A denied call is exactly what an audit trail needs to show, so recording is
        // not conditional on the call running.
        var (_, result) = Assert.Single(_recorder.Records);
        Assert.True(result.Denied);
    }

    [Fact]
    public async Task ExecuteAsync_RecordsACallThatFailed()
    {
        var tool = new EchoTool
        {
            Behaviour = (_, _) => throw new InvalidOperationException("boom"),
        };

        var executor = CreateExecutor(tool);

        await executor.ExecuteAsync(Invocation(), default);

        var (_, result) = Assert.Single(_recorder.Records);
        Assert.True(result.IsError);
        Assert.False(result.Denied);
    }

    [Fact]
    public async Task ExecuteAsync_StillReturnsTheResultWhenRecordingFails()
    {
        _recorder.ThrowOnRecord = new InvalidOperationException("database down");
        var executor = CreateExecutor(new EchoTool());

        // Losing the audit row is bad; failing the user's call because of it is worse.
        var result = await executor.ExecuteAsync(Invocation(), default);

        Assert.False(result.IsError);
    }

    [Fact]
    public async Task ExecuteAsync_EchoesTheToolUseIdBackUnchanged()
    {
        var executor = CreateExecutor(new EchoTool());

        var result = await executor.ExecuteAsync(Invocation(), default);

        // The API rejects the next request if a tool_use id has no matching result.
        Assert.Equal("toolu_1", result.ToolUseId);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsANullInvocation()
    {
        var executor = CreateExecutor(new EchoTool());

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => executor.ExecuteAsync(null!, default));
    }
}
