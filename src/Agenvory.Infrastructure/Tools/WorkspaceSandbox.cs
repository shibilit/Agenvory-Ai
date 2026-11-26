using Microsoft.Extensions.Options;

namespace Agenvory.Infrastructure.Tools;

/// <summary>
/// Turns a path a model asked for into a path on disk, or refuses it.
/// </summary>
/// <remarks>
/// The single place path safety is decided, so the file tools cannot each get it
/// slightly wrong. Resolution is done by the filesystem, not by string inspection:
/// checking for <c>".."</c> in the text misses symlinks, <c>~</c>, UNC paths, alternate
/// separators and encoded forms. The only question that matters is where the path
/// actually lands once fully resolved.
/// </remarks>
public sealed class WorkspaceSandbox
{
    private readonly WorkspaceOptions _options;

    public WorkspaceSandbox(IOptions<WorkspaceOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options.Value;
        Root = Path.GetFullPath(_options.RootPath);
    }

    /// <summary>The fully resolved sandbox root.</summary>
    public string Root { get; }

    public WorkspaceOptions Options => _options;

    /// <summary>Creates the sandbox root if it does not exist.</summary>
    public void EnsureRootExists() => Directory.CreateDirectory(Root);

    /// <summary>
    /// Resolves a workspace-relative path.
    /// </summary>
    /// <returns>
    /// The absolute path, or null with <paramref name="error"/> set when the path is
    /// refused.
    /// </returns>
    public string? Resolve(string? requestedPath, out string? error)
    {
        if (string.IsNullOrWhiteSpace(requestedPath))
        {
            error = "No path was given.";
            return null;
        }

        // An absolute path is refused outright rather than silently reinterpreted: a
        // model asking for C:\Windows\... or /etc/passwd should be told no, not quietly
        // handed a different file.
        if (Path.IsPathRooted(requestedPath))
        {
            error =
                "Paths must be relative to the workspace root. " +
                "Absolute paths are not allowed.";
            return null;
        }

        string resolved;

        try
        {
            resolved = Path.GetFullPath(Path.Combine(Root, requestedPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"The path could not be read: {ex.Message}";
            return null;
        }

        // The containment check, after full resolution. The trailing separator stops
        // "C:\work-other" from passing as inside "C:\work".
        var rootWithSeparator = Root.EndsWith(Path.DirectorySeparatorChar)
            ? Root
            : Root + Path.DirectorySeparatorChar;

        if (!resolved.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(resolved, Root, StringComparison.OrdinalIgnoreCase))
        {
            error = "The path is outside the workspace.";
            return null;
        }

        if (IsDenied(resolved))
        {
            error = "That file is not readable or writable through this tool.";
            return null;
        }

        error = null;
        return resolved;
    }

    /// <summary>The path as the model should see it: relative, forward slashes.</summary>
    public string ToRelative(string absolutePath) =>
        Path.GetRelativePath(Root, absolutePath).Replace('\\', '/');

    /// <summary>
    /// True when any segment of the path matches a denied name or extension pattern.
    /// </summary>
    /// <remarks>
    /// Every segment, not just the file name — a denied directory such as <c>.git</c>
    /// must also hide everything under it.
    /// </remarks>
    private bool IsDenied(string absolutePath)
    {
        var relative = Path.GetRelativePath(Root, absolutePath);

        var segments = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        foreach (var segment in segments)
        {
            foreach (var pattern in _options.DeniedPatterns)
            {
                if (pattern.StartsWith('*'))
                {
                    if (segment.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                else if (string.Equals(segment, pattern, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
