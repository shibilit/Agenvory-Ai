using System.Text.Json;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Tools;

namespace Agenvory.Infrastructure.Tools;

/// <summary>
/// Writes a text file into the workspace sandbox — the controlled workspace the
/// Developer agent generates code into.
/// </summary>
/// <remarks>
/// It creates and replaces files inside the sandbox and nothing else. There is no
/// delete, no rename, no append-to-arbitrary-path, and no way out of the root. A write
/// is still a side effect, so the sandbox is the whole safety story here and the
/// denied-pattern list applies to writes as well as reads: a tool that could create a
/// <c>.env</c> or an <c>id_rsa</c> in the workspace would be a way to plant one.
/// </remarks>
public sealed class FileWriteTool : ITool
{
    private readonly WorkspaceSandbox _sandbox;

    public FileWriteTool(WorkspaceSandbox sandbox) => _sandbox = sandbox;

    public string Name => ToolNames.FileWrite;

    public string Description =>
        "Write a UTF-8 text file into the agent workspace, creating parent directories " +
        "as needed and replacing the file if it already exists. The path must be relative " +
        "to the workspace root; absolute paths and paths outside the workspace are refused. " +
        "This tool cannot delete or move files.";

    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "path": {
              "type": "string",
              "description": "Path to write, relative to the workspace root.",
              "minLength": 1,
              "maxLength": 1024
            },
            "content": {
              "type": "string",
              "description": "The full text to write. Replaces any existing content."
            }
          },
          "required": ["path", "content"],
          "additionalProperties": false
        }
        """;

    public bool RequiresApproval => false;

    public async Task<ToolOutput> ExecuteAsync(ToolInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        var request = JsonSerializer.Deserialize<WriteRequest>(
            input.Json, JsonSerializerOptions.Web);

        var path = _sandbox.Resolve(request?.Path, out var error);

        if (path is null)
        {
            return ToolOutput.Failure(error!);
        }

        var content = request!.Content ?? string.Empty;
        var bytes = System.Text.Encoding.UTF8.GetByteCount(content);

        if (bytes > _sandbox.Options.MaxWriteBytes)
        {
            return ToolOutput.Failure(
                $"The content is {bytes} bytes, over the {_sandbox.Options.MaxWriteBytes}-byte limit.");
        }

        try
        {
            var directory = Path.GetDirectoryName(path);

            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var existed = File.Exists(path);

            await File.WriteAllTextAsync(path, content, cancellationToken);

            return ToolOutput.Success(JsonSerializer.Serialize(new
            {
                path = _sandbox.ToRelative(path),
                bytes,
                // Said explicitly, so a model that meant to create a new file learns it
                // overwrote one instead.
                replaced = existed,
            }));
        }
        catch (IOException ex)
        {
            return ToolOutput.Failure($"The file could not be written: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            return ToolOutput.Failure($"Access denied: {ex.Message}");
        }
    }

    private sealed record WriteRequest(string? Path, string? Content);
}
