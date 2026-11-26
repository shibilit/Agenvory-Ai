using Agenvory.Application.Tools;

namespace Agenvory.API.Extensions;

/// <summary>
/// The tool catalogue: what this deployment can do, and which calls need approval.
/// </summary>
public static class ToolEndpoints
{
    public static IEndpointRouteBuilder MapToolEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        routes.MapGet("/api/v1/tools", (IToolRegistry registry) =>
            Results.Ok(registry.Definitions
                .Select(definition => new
                {
                    name = definition.Name,
                    description = definition.Description,
                    requiresApproval = definition.RequiresApproval,
                    inputSchema = definition.InputSchema,
                })
                .ToList()))
        .WithTags("Tools")
        .WithName("ListTools")
        .WithSummary("Lists the registered tools with their input schemas.");

        return routes;
    }
}
