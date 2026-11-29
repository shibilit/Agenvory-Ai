using Agenvory.Infrastructure.Tools;
using Microsoft.Extensions.Options;

namespace Agenvory.UnitTests.Tools;

/// <summary>
/// Path containment. This is the whole safety story for the file tools, so it is tested
/// against the escapes an attacker would actually try rather than only the happy path.
/// </summary>
public class WorkspaceSandboxTests : IDisposable
{
    private readonly string _root;
    private readonly WorkspaceSandbox _sandbox;

    public WorkspaceSandboxTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"agenvory-sandbox-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);

        _sandbox = new WorkspaceSandbox(
            Options.Create(new WorkspaceOptions { RootPath = _root }));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("src/Program.cs")]
    [InlineData("a/b/c/deep.md")]
    [InlineData("./notes.txt")]
    [InlineData("src/../notes.txt")]
    public void Resolve_AcceptsPathsThatLandInsideTheRoot(string requested)
    {
        var resolved = _sandbox.Resolve(requested, out var error);

        Assert.Null(error);
        Assert.NotNull(resolved);
        Assert.StartsWith(_root, resolved);
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("../../outside.txt")]
    [InlineData("src/../../outside.txt")]
    [InlineData("a/b/../../../outside.txt")]
    [InlineData("..")]
    public void Resolve_RefusesAnythingThatEscapesTheRoot(string requested)
    {
        // Resolution is done by the filesystem, not by looking for ".." in the text —
        // the only question that matters is where the path lands.
        var resolved = _sandbox.Resolve(requested, out var error);

        Assert.Null(resolved);
        Assert.Equal("The path is outside the workspace.", error);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\drivers\etc\hosts")]
    [InlineData("/etc/passwd")]
    [InlineData(@"\\server\share\file.txt")]
    [InlineData("C:/Windows/System32/config/SAM")]
    // Drive-relative: on Windows this means "wherever C: is currently pointing",
    // which is not a place the caller named.
    [InlineData(@"C:secrets.txt")]
    public void Resolve_RefusesAnAbsolutePathOutright(string requested)
    {
        // Refused rather than reinterpreted: a model asking for /etc/passwd should be
        // told no, not quietly handed a different file.
        //
        // Judged the same way on every platform. These ran only on Windows until CI
        // put them on Linux, where Path.IsPathRooted calls a Windows path *relative* —
        // so C:\Windows\... fell through and was created inside the sandbox as one
        // oddly-named file. Contained, so never an escape, but a control that answers
        // differently in development and in production is not one anybody can reason
        // about, and the containers only ever run Linux.
        var resolved = _sandbox.Resolve(requested, out var error);

        Assert.Null(resolved);
        Assert.Contains("must be relative", error);
    }

    [Theory]
    [InlineData(@"logs\.env")]
    [InlineData(@"nested\deeper\.env")]
    [InlineData(@"a/b\c\.env")]
    public void Resolve_TreatsABackslashAsASeparatorOnEveryPlatform(string requested)
    {
        // On Unix, Path.DirectorySeparatorChar and AltDirectorySeparatorChar are both
        // '/', so splitting on the host's separators leaves logs\.env whole — one
        // segment, which the denied-pattern check never recognizes as .env. It would
        // then be written as a single file with backslashes in its name, defeating a
        // rule that holds perfectly well on Windows.
        var resolved = _sandbox.Resolve(requested, out var error);

        Assert.Null(resolved);
        Assert.Equal("That file is not readable or writable through this tool.", error);
    }

    [Fact]
    public void Resolve_NormalizesBackslashesInAnAllowedPath()
    {
        // The other half: a legitimate nested path written with backslashes resolves to
        // the same place a forward-slash one does, rather than becoming a single file
        // with a strange name.
        var viaBackslash = _sandbox.Resolve(@"reports\q3\summary.md", out var backslashError);
        var viaForward = _sandbox.Resolve("reports/q3/summary.md", out var forwardError);

        Assert.Null(backslashError);
        Assert.Null(forwardError);
        Assert.Equal(viaForward, viaBackslash);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Resolve_RefusesAnEmptyPath(string? requested)
    {
        Assert.Null(_sandbox.Resolve(requested, out var error));
        Assert.Equal("No path was given.", error);
    }

    [Fact]
    public void Resolve_DoesNotTreatASiblingDirectoryWithTheSamePrefixAsInside()
    {
        // "C:\work-other" starts with "C:\work" as a string but is a different
        // directory. Without the separator check this is a silent escape.
        var sibling = _root + "-other";
        Directory.CreateDirectory(sibling);

        try
        {
            var escape = Path.Combine("..", Path.GetFileName(sibling), "file.txt");

            Assert.Null(_sandbox.Resolve(escape, out var error));
            Assert.Equal("The path is outside the workspace.", error);
        }
        finally
        {
            Directory.Delete(sibling, recursive: true);
        }
    }

    [Fact]
    public void Resolve_AcceptsTheRootItself()
    {
        Assert.NotNull(_sandbox.Resolve(".", out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData(".env")]
    [InlineData("config/.env")]
    [InlineData("certs/server.pem")]
    [InlineData("keys/private.key")]
    [InlineData("id_rsa")]
    [InlineData("secrets.json")]
    public void Resolve_RefusesFilesOnTheDeniedList(string requested)
    {
        // Defence in depth: the workspace should never hold a secret, but it
        // accumulates whatever gets written into it.
        Assert.Null(_sandbox.Resolve(requested, out var error));
        Assert.Contains("not readable or writable", error);
    }

    [Theory]
    [InlineData(".git/config")]
    [InlineData(".ssh/known_hosts")]
    [InlineData("nested/.git/HEAD")]
    public void Resolve_RefusesAnythingUnderADeniedDirectory(string requested)
    {
        // Every path segment is checked, not just the file name, so a denied directory
        // hides everything beneath it.
        Assert.Null(_sandbox.Resolve(requested, out var error));
        Assert.Contains("not readable or writable", error);
    }

    [Fact]
    public void Resolve_IgnoresCasingWhenMatchingDeniedNames()
    {
        Assert.Null(_sandbox.Resolve(".ENV", out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void Resolve_AllowsAFileThatMerelyContainsADeniedNameAsASubstring()
    {
        // ".environment.md" is not ".env", and over-blocking is its own failure.
        Assert.NotNull(_sandbox.Resolve("docs/.environment.md", out var error));
        Assert.Null(error);
    }

    [Fact]
    public void ToRelative_ReportsPathsAsTheModelSentThem()
    {
        var resolved = _sandbox.Resolve("src/Program.cs", out _)!;

        Assert.Equal("src/Program.cs", _sandbox.ToRelative(resolved));
    }

    [Fact]
    public void Root_IsFullyResolved()
    {
        var sandbox = new WorkspaceSandbox(Options.Create(new WorkspaceOptions
        {
            RootPath = Path.Combine(_root, "sub", ".."),
        }));

        Assert.Equal(Path.GetFullPath(_root), sandbox.Root);
    }
}
