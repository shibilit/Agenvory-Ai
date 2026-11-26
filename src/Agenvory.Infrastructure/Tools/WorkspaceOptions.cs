using System.ComponentModel.DataAnnotations;

namespace Agenvory.Infrastructure.Tools;

/// <summary>
/// The sandbox the file tools are confined to. Bound from the <c>Workspace</c>
/// configuration section.
/// </summary>
public sealed class WorkspaceOptions
{
    public const string SectionName = "Workspace";

    /// <summary>
    /// The only directory the file tools may touch. Everything outside is unreachable,
    /// whatever path a model asks for.
    /// </summary>
    [Required(AllowEmptyStrings = false)]
    public string RootPath { get; set; } =
        Path.Combine(Path.GetTempPath(), "agenvory-workspace");

    /// <summary>Largest file the read tool will return, in bytes.</summary>
    [Range(1_024, 10_485_760)]
    public int MaxReadBytes { get; set; } = 1_048_576;

    /// <summary>Largest file the write tool will create, in bytes.</summary>
    [Range(1_024, 10_485_760)]
    public int MaxWriteBytes { get; set; } = 1_048_576;

    /// <summary>
    /// File names and extensions the tools refuse even inside the sandbox.
    /// </summary>
    /// <remarks>
    /// Defence in depth. The sandbox root should never contain a secret in the first
    /// place, but a workspace accumulates whatever gets written into it, and one
    /// careless copy of a <c>.env</c> should not become readable by a model that was
    /// steered into asking for it.
    /// </remarks>
    public IList<string> DeniedPatterns { get; set; } =
    [
        ".env", ".env.local", ".git", ".ssh", ".npmrc", ".netrc",
        "id_rsa", "id_ed25519", "credentials", "secrets.json",
        "*.pem", "*.key", "*.pfx", "*.p12", "*.keystore",
    ];
}
