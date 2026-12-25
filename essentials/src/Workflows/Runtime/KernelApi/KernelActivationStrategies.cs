using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>Lists the activation strategies an author can choose on this host.</summary>
internal static class KernelActivationStrategies
{
    internal const string Route = "runtime/workflows/activation-strategies";

    internal sealed record Listing(IReadOnlyList<Item> Items);

    internal sealed record Item(string Alias, string DisplayName, string Description, bool RequiresCorrelationId);

    internal static void Map(IEndpointRouteBuilder routes) =>
        routes.MapGet(Route, ([FromServices] IEnumerable<IWorkflowActivationStrategy> strategies) => TypedResults.Ok(new Listing(
                [.. strategies.Select(strategy => new Item(strategy.Alias, strategy.DisplayName, strategy.Description, strategy.RequiresCorrelationId))])))
            .WithOwner(WorkflowsRuntimeKernelRetainedApiFeature.RouteOwner)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeRead)
            .WithName("ListActivationStrategies");
}
