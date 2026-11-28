using System.ComponentModel.DataAnnotations;

namespace Agenvory.API.Realtime;

/// <summary>
/// Which browser origins may call this API. Bound from the <c>Dashboard</c> section.
/// </summary>
/// <remarks>
/// A list, never a wildcard. <c>AllowAnyOrigin</c> cannot be combined with
/// <c>AllowCredentials</c>, which Milestone 11 will need for cookie or bearer auth, so a
/// wildcard now would be a thing to unpick later — and in the meantime it would let any
/// page the browser happens to load read this API's responses. The default is the local
/// Next.js dev server and nothing else.
/// </remarks>
public sealed class DashboardOptions
{
    public const string SectionName = "Dashboard";

    public const string CorsPolicyName = "AgenvoryDashboard";

    [MinLength(1)]
    public string[] AllowedOrigins { get; set; } =
    [
        "http://localhost:3000",
        "http://127.0.0.1:3000",
    ];
}
