using System.Text.Json;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Tools;

namespace Agenvory.Infrastructure.Tools;

/// <summary>
/// Reads a text file from the workspace sandbox. Read-only by construction: it has no
/// code path that writes, deletes or executes.
/// </summary>
public sealed class FileReadTool : ITool
{
    private readonly WorkspaceSandbox _sandbox;

    public FileReadTool(WorkspaceSandbox sandbox) => _sandbox = sandbox;

    public string Name => ToolNames.FileRead;

    public string Description =>
        "Read a UTF-8 text file from the agent workspace. The path must be relative to " +
        "the workspace root; absolute paths and paths outside the workspace are refused. " +
        "Returns the file's text, or an error describing why it could not be read.";

    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "path": {
              "type": "string",
              "description": "Path to the file, relative to the workspace root.",
              "minLength": 1,
              "maxLength": 1024
            }
          },
          "required": ["path"],
          "additionalProperties": false
        }
        """;

    public bool RequiresApproval => false;

    public async Task<ToolOutput> ExecuteAsync(ToolInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        var request = JsonSerializer.Deserialize<ReadRequest>(
            input.Json, JsonSerializerOptions.Web);

        var path = _sandbox.Resolve(request?.Path, out var error);

        if (path is null)
        {
            return ToolOutput.Failure(error!);
        }

        if (!File.Exists(path))
        {
            // Directories are reported as "no such file" rather than as a different
            // kind of thing, so the tool's surface stays one answer per question.
            return ToolOutput.Failure(
                $"No file at '{request!.Path}' in the workspace.");
        }

        var info = new FileInfo(path);

        if (info.Length > _sandbox.Options.MaxReadBytes)
        {
            return ToolOutput.Failure(
                $"The file is {info.Length} bytes, over the {_sandbox.Options.MaxReadBytes}-byte limit.");
        }

        string content;

        try
        {
            content = await File.ReadAllTextAsync(path, cancellationToken);
        }
        catch (IOException ex)
        {
            return ToolOutput.Failure($"The file could not be read: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            return ToolOutput.Failure($"Access denied: {ex.Message}");
        }

        return ToolOutput.Success(JsonSerializer.Serialize(new
        {
            path = _sandbox.ToRelative(path),
            bytes = info.Length,
            content,
        }));
    }

    private sealed record ReadRequest(string? Path);
}
