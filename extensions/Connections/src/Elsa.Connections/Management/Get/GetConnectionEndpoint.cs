using Elsa.Api.AspNetCore;
using Elsa.Connections.Core;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Connections.ConnectionsHttp;

namespace Elsa.Connections.Management.Get;

internal static class GetConnectionEndpoint
{
    public static void Map(EndpointGroup api) =>
        api.MapUnboundOperation("GET", ConnectionRoute, "ConnectionsGet",
                typeof(ConnectionMetadata), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, WorkflowDesignRead, ConnectionsPermissions.Manage);

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        var result = await context.RequestServices.GetRequiredService<GetConnection>().HandleAsync(tenantId, RouteName(context), context.RequestAborted);
        await (result is null ? Results.NotFound() : Json(result)).ExecuteAsync(context);
    }
}
