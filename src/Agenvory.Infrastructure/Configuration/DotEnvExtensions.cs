using Microsoft.Extensions.Configuration;

namespace Agenvory.Infrastructure.Configuration;

/// <summary>
/// Loads the repository's git-ignored <c>.env</c> into configuration for local
/// development, so <c>dotnet run</c> sees the same variables Docker Compose injects.
/// Lives here rather than in either host, because the API and the Worker both need it
/// and must read the same file.
/// </summary>
/// <remarks>
/// Real environment variables always win — a value already present in configuration is
/// never overwritten. This is a development convenience only; deployed environments
/// supply configuration through environment variables or a secret manager, and no
/// <c>.env</c> file is shipped.
/// </remarks>
public static class DotEnvExtensions
{
    public static IConfigurationBuilder AddDotEnvFile(
        this IConfigurationBuilder builder,
        IConfiguration existing,
        string fileName = ".env")
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(existing);

        var path = FindUpwards(fileName);
        if (path is null)
        {
            return builder;
        }

        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawLine in File.ReadLines(path))
        {
            var line = rawLine.Trim();

            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var separator = line.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim().Trim('"');

            if (key.Length == 0 || value.Length == 0)
            {
                continue;
            }

            // Environment-variable style (Claude__ApiKey) to configuration key
            // (Claude:ApiKey).
            var configKey = key.Replace("__", ":", StringComparison.Ordinal);

            if (existing[configKey] is null)
            {
                values[configKey] = value;
            }
        }

        return values.Count == 0 ? builder : builder.AddInMemoryCollection(values);
    }

    private static string? FindUpwards(string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        for (var depth = 0; depth < 8 && directory is not null; depth++)
        {
            var candidate = Path.Combine(directory.FullName, fileName);

            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
