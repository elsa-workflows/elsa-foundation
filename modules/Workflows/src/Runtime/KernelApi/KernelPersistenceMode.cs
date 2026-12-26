using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>Tells an author which mode a workflow gets that chooses none.</summary>
internal static class KernelPersistenceMode
{
    internal const string Route = "runtime/workflows/persistence-mode";

    internal sealed record HostDefault(string PersistenceMode);

    internal static void Map(IEndpointRouteBuilder routes) =>
        routes.MapGet(Route, ([FromServices] IRuntimePersistenceModeResolver modes) => TypedResults.Ok(new HostDefault(modes.Default.ToString())))
            .WithOwner(WorkflowsRuntimeKernelRetainedApiFeature.RouteOwner)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeRead)
            .WithName("ReadDefaultPersistenceMode");
}
