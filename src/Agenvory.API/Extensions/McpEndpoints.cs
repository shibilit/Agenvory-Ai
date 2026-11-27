using Agenvory.Infrastructure.Mcp;
using Microsoft.Extensions.Options;

namespace Agenvory.API.Extensions;

/// <summary>
/// What happened to each configured MCP server.
/// </summary>
/// <remarks>
/// A server that failed to connect is reported, not hidden. An agent granted its tools
/// would otherwise look mysteriously incapable, with the reason buried in a startup log.
/// </remarks>
public static class McpEndpoints
{
    public static IEndpointRouteBuilder MapMcpEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        routes.MapGet("/api/v1/mcp", (
            McpToolCatalog catalog,
            IOptions<McpOptions> options) =>
        {
            var statuses = catalog.Statuses;

            return Results.Ok(new
            {
                enabled = options.Value.Enabled,
                configuredServers = options.Value.Servers.Count,
                connectedServers = statuses.Count(status => status.Connected),
                tools = catalog.GetTools().Count,
                servers = statuses
                    .Select(status => new
                    {
                        name = status.Name,
                        connected = status.Connected,
                        problem = status.Problem,
                        tools = status.Tools,
                        grantedTo = status.GrantedTo,
                    })
                    .ToList(),
            });
        })
        .WithTags("MCP")
        .WithName("GetMcpStatus")
        .WithSummary("Reports the configured MCP servers, their tools and who may use them.");

        return routes;
    }
}
