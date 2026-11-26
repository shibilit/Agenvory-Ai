using System.Text.Json;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Tools;
using Agenvory.Infrastructure.Tools;
using Microsoft.Extensions.Options;

namespace Agenvory.UnitTests.Tools;

public class FileToolTests : IDisposable
{
    private readonly string _root;
    private readonly WorkspaceSandbox _sandbox;
    private readonly FileReadTool _read;
    private readonly FileWriteTool _write;

    public FileToolTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"agenvory-files-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);

        _sandbox = new WorkspaceSandbox(Options.Create(new WorkspaceOptions
        {
            RootPath = _root,
            MaxReadBytes = 1_024,
            MaxWriteBytes = 1_024,
        }));

        _read = new FileReadTool(_sandbox);
        _write = new FileWriteTool(_sandbox);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private static ToolInput Input(object payload) =>
        new(JsonSerializer.Serialize(payload));

    private static JsonElement Parse(ToolOutput output) =>
        JsonDocument.Parse(output.Json).RootElement;

    // ---------- names and schemas ----------

    [Fact]
    public void TheToolsUseTheNamesAgentPermissionListsReference()
    {
        Assert.Equal(ToolNames.FileRead, _read.Name);
        Assert.Equal(ToolNames.FileWrite, _write.Name);
    }

    [Fact]
    public void TheSchemasForbidUndeclaredProperties()
    {
        foreach (var schema in new[] { _read.InputSchema, _write.InputSchema })
        {
            var root = JsonDocument.Parse(schema).RootElement;

            Assert.False(root.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal("object", root.GetProperty("type").GetString());
        }
    }

    [Fact]
    public void NeitherFileToolClaimsToNeedApproval()
    {
        // They are confined to the sandbox, which is what makes them safe without one.
        Assert.False(_read.RequiresApproval);
        Assert.False(_write.RequiresApproval);
    }

    // ---------- reading ----------

    [Fact]
    public async Task Read_ReturnsTheFileContents()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "notes.txt"), "hello workspace");

        var output = await _read.ExecuteAsync(Input(new { path = "notes.txt" }), default);

        Assert.False(output.IsError);
        Assert.Equal("hello workspace", Parse(output).GetProperty("content").GetString());
        Assert.Equal("notes.txt", Parse(output).GetProperty("path").GetString());
    }

    [Fact]
    public async Task Read_ReadsFromASubdirectory()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        await File.WriteAllTextAsync(Path.Combine(_root, "src", "Program.cs"), "// code");

        var output = await _read.ExecuteAsync(Input(new { path = "src/Program.cs" }), default);

        Assert.False(output.IsError);
        Assert.Equal("// code", Parse(output).GetProperty("content").GetString());
    }

    [Fact]
    public async Task Read_ReportsAMissingFile()
    {
        var output = await _read.ExecuteAsync(Input(new { path = "nothing.txt" }), default);

        Assert.True(output.IsError);
        Assert.Contains("No file at 'nothing.txt'", output.FailureReason);
    }

    [Fact]
    public async Task Read_RefusesAFileOverTheSizeLimit()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "big.txt"), new string('x', 2_000));

        var output = await _read.ExecuteAsync(Input(new { path = "big.txt" }), default);

        Assert.True(output.IsError);
        Assert.Contains("over the 1024-byte limit", output.FailureReason);
    }

    [Fact]
    public async Task Read_RefusesAPathOutsideTheWorkspace()
    {
        await File.WriteAllTextAsync(
            Path.Combine(Path.GetDirectoryName(_root)!, "outside.txt"), "secret");

        try
        {
            var output = await _read.ExecuteAsync(Input(new { path = "../outside.txt" }), default);

            Assert.True(output.IsError);
            Assert.Equal("The path is outside the workspace.", output.FailureReason);
        }
        finally
        {
            File.Delete(Path.Combine(Path.GetDirectoryName(_root)!, "outside.txt"));
        }
    }

    [Fact]
    public async Task Read_RefusesADeniedFileEvenInsideTheWorkspace()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, ".env"), "SECRET=1");

        var output = await _read.ExecuteAsync(Input(new { path = ".env" }), default);

        Assert.True(output.IsError);
        Assert.Contains("not readable or writable", output.FailureReason);
    }

    [Fact]
    public async Task Read_ReportsADirectoryAsNoSuchFile()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));

        var output = await _read.ExecuteAsync(Input(new { path = "src" }), default);

        Assert.True(output.IsError);
    }

    // ---------- writing ----------

    [Fact]
    public async Task Write_CreatesAFile()
    {
        var output = await _write.ExecuteAsync(
            Input(new { path = "out.txt", content = "generated" }), default);

        Assert.False(output.IsError);
        Assert.False(Parse(output).GetProperty("replaced").GetBoolean());
        Assert.Equal("generated", await File.ReadAllTextAsync(Path.Combine(_root, "out.txt")));
    }

    [Fact]
    public async Task Write_CreatesMissingDirectories()
    {
        var output = await _write.ExecuteAsync(
            Input(new { path = "a/b/c/file.txt", content = "deep" }), default);

        Assert.False(output.IsError);
        Assert.True(File.Exists(Path.Combine(_root, "a", "b", "c", "file.txt")));
    }

    [Fact]
    public async Task Write_SaysWhenItReplacedAnExistingFile()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "out.txt"), "first");

        var output = await _write.ExecuteAsync(
            Input(new { path = "out.txt", content = "second" }), default);

        // Said explicitly, so a model that meant to create a new file learns it
        // overwrote one.
        Assert.True(Parse(output).GetProperty("replaced").GetBoolean());
        Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(_root, "out.txt")));
    }

    [Fact]
    public async Task Write_RefusesAPathOutsideTheWorkspace()
    {
        var output = await _write.ExecuteAsync(
            Input(new { path = "../escape.txt", content = "nope" }), default);

        Assert.True(output.IsError);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_root)!, "escape.txt")));
    }

    [Fact]
    public async Task Write_RefusesToCreateADeniedFile()
    {
        // A tool that could create a .env or an id_rsa in the workspace would be a way
        // to plant one for something else to pick up.
        var output = await _write.ExecuteAsync(
            Input(new { path = ".env", content = "SECRET=1" }), default);

        Assert.True(output.IsError);
        Assert.False(File.Exists(Path.Combine(_root, ".env")));
    }

    [Fact]
    public async Task Write_RefusesContentOverTheSizeLimit()
    {
        var output = await _write.ExecuteAsync(
            Input(new { path = "big.txt", content = new string('x', 2_000) }), default);

        Assert.True(output.IsError);
        Assert.Contains("over the 1024-byte limit", output.FailureReason);
        Assert.False(File.Exists(Path.Combine(_root, "big.txt")));
    }

    [Fact]
    public async Task Write_AcceptsEmptyContent()
    {
        var output = await _write.ExecuteAsync(
            Input(new { path = "empty.txt", content = "" }), default);

        Assert.False(output.IsError);
        Assert.Equal(string.Empty, await File.ReadAllTextAsync(Path.Combine(_root, "empty.txt")));
    }

    [Fact]
    public async Task WriteThenRead_RoundTrips()
    {
        await _write.ExecuteAsync(
            Input(new { path = "src/notes.md", content = "# Notes" }), default);

        var output = await _read.ExecuteAsync(Input(new { path = "src/notes.md" }), default);

        Assert.Equal("# Notes", Parse(output).GetProperty("content").GetString());
    }
}
