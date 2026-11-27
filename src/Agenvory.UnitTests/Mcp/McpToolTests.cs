using System.Text.Json;
using Agenvory.Application.Tools;
using Agenvory.Infrastructure.Mcp;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Agenvory.UnitTests.Mcp;

public class McpToolTests
{
    private readonly FakeMcpSession _session = new();

    private McpTool CreateTool() => new(
        _session,
        remoteName: "read_file",
        name: "mcp__files__read_file",
        description: "[via the 'files' MCP server] Read a file.",
        inputSchema: """
            {
              "type": "object",
              "properties": { "path": { "type": "string" } },
              "required": ["path"],
              "additionalProperties": false
            }
            """);

    [Fact]
    public async Task ExecuteAsync_CallsTheServerUnderItsRemoteName()
    {
        var tool = CreateTool();

        await tool.ExecuteAsync(new ToolInput("""{"path":"notes.txt"}"""), default);

        // The namespace prefix is for this side only; the server knows nothing of it.
        var (remoteName, arguments) = Assert.Single(_session.Calls);
        Assert.Equal("read_file", remoteName);
        Assert.Contains("notes.txt", arguments);
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsTheServersResult()
    {
        var tool = CreateTool();

        var output = await tool.ExecuteAsync(new ToolInput("""{"path":"notes.txt"}"""), default);

        Assert.False(output.IsError);
        Assert.Equal("file contents",
            JsonDocument.Parse(output.Json).RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public async Task ExecuteAsync_PassesAServerSideErrorThroughAsAnError()
    {
        _session.Behaviour = (_, _) => new McpCallResult("""{"error":"no such file"}""", true);
        var tool = CreateTool();

        var output = await tool.ExecuteAsync(new ToolInput("""{"path":"gone.txt"}"""), default);

        Assert.True(output.IsError);
        Assert.Contains("'files' MCP server reported an error", output.FailureReason);
    }

    [Fact]
    public async Task ExecuteAsync_ReportsAnUnreachableServerWithoutThrowing()
    {
        _session.ThrowOnCall = new IOException("broken pipe");
        var tool = CreateTool();

        // One dead server must not fail the whole run; the model is told so it can try
        // something else.
        var output = await tool.ExecuteAsync(new ToolInput("""{"path":"notes.txt"}"""), default);

        Assert.True(output.IsError);
        Assert.Contains("could not be reached", output.FailureReason);
        Assert.Contains("broken pipe", output.FailureReason);
    }

    [Fact]
    public async Task ExecuteAsync_LetsCancellationPropagate()
    {
        _session.ThrowOnCall = new OperationCanceledException();
        var tool = CreateTool();

        // Cancellation belongs to the executor and the run, not to the tool.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => tool.ExecuteAsync(new ToolInput("{}"), default));
    }

    [Fact]
    public void AnMcpToolNeverDeclaresItselfApprovalFree_OnTheServersWord()
    {
        // A remote server marking its own tool harmless would be grading its own
        // homework. Control lives in configuration instead.
        Assert.False(CreateTool().RequiresApproval);
    }

    [Fact]
    public async Task AnMcpTool_GoesThroughTheSameGateAsABuiltInTool()
    {
        var tool = CreateTool();
        var registry = new ToolRegistry([], [new SingleToolSource(tool)]);

        var executor = new ToolExecutor(
            registry,
            new NoOpRecorder(),
            Options.Create(new ToolOptions()),
            NullLogger<ToolExecutor>.Instance);

        // Refused for lacking permission, exactly as a built-in tool would be.
        var denied = await executor.ExecuteAsync(
            new ToolInvocation("toolu_1", tool.Name, """{"path":"a.txt"}""", [], null, "writer"),
            default);

        Assert.True(denied.Denied);
        Assert.Empty(_session.Calls);

        // Refused for failing the server's own schema, before the server is troubled.
        var invalid = await executor.ExecuteAsync(
            new ToolInvocation("toolu_2", tool.Name, """{"wrong":"shape"}""", [tool.Name]),
            default);

        Assert.True(invalid.Denied);
        Assert.Empty(_session.Calls);

        // Granted and valid: now it runs.
        var allowed = await executor.ExecuteAsync(
            new ToolInvocation("toolu_3", tool.Name, """{"path":"a.txt"}""", [tool.Name]),
            default);

        Assert.False(allowed.IsError);
        Assert.Single(_session.Calls);
    }

    private sealed class SingleToolSource : IToolSource
    {
        private readonly ITool _tool;

        public SingleToolSource(ITool tool) => _tool = tool;

        public int Revision => 1;

        public IReadOnlyList<ITool> GetTools() => [_tool];
    }

    private sealed class NoOpRecorder : IToolExecutionRecorder
    {
        public Task RecordAsync(
            ToolInvocation invocation,
            ToolInvocationResult result,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
