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
        //
        // Judged the same way on every platform, not through Path.IsPathRooted, which
        // answers differently depending on where it runs. On Linux that call says
        // `C:\Windows\System32\drivers\etc\hosts` is a *relative* path -- one file whose
        // name happens to contain colons and backslashes -- so it fell through and was
        // created inside the sandbox. Contained, so not an escape, but a path that is
        // refused in development and accepted in production is not a control anybody
        // can reason about. CI found this the first time these tests ran on Linux,
        // which is also the only place this ships.
        if (IsAbsolute(requestedPath))
        {
            error =
                "Paths must be relative to the workspace root. " +
                "Absolute paths are not allowed.";
            return null;
        }

        // Backslash means "separator" here whatever the platform. Path.Combine and the
        // segment split below both use the host's separators, so on Linux `logs\.env`
        // would be a single file name: it would not be split, and the denied-pattern
        // check would never see a `.env` segment to refuse. Normalising first means the
        // same request is broken into the same segments everywhere.
        var normalized = requestedPath.Replace('\\', '/');

        string resolved;

        try
        {
            resolved = Path.GetFullPath(Path.Combine(Root, normalized));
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

    /// <summary>
    /// Whether a requested path points somewhere absolute, judged identically on every
    /// platform.
    /// </summary>
    /// <remarks>
    /// Four shapes, all refused: a Unix root (<c>/etc/passwd</c>), a UNC share
    /// (<c>\\server\share</c>), a drive-qualified Windows path (<c>C:\Windows</c>), and
    /// whatever the host itself considers rooted. The last is kept so a platform with
    /// a rooting rule not listed here is still covered; the first three exist because
    /// the host's own answer is not the same on Windows and Linux.
    /// </remarks>
    private static bool IsAbsolute(string requestedPath)
    {
        var path = requestedPath.Replace('\\', '/');

        if (path.StartsWith('/'))
        {
            return true;
        }

        // A drive letter, with or without a separator: `C:`, `C:/x`, and the
        // drive-relative `C:x`, which on Windows means "wherever C: is pointing".
        if (path.Length >= 2 && path[1] == ':' && char.IsLetter(path[0]))
        {
            return true;
        }

        return Path.IsPathRooted(requestedPath);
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

        // Both slashes, always. On Unix Path.AltDirectorySeparatorChar is also '/', so
        // splitting on the host's separators alone would leave a backslash inside a
        // segment and a denied name could hide behind one.
        var segments = relative.Split(
            ['/', '\\'],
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
