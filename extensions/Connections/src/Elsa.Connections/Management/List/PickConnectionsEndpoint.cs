using Elsa.Api.AspNetCore;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Connections.ConnectionsHttp;

namespace Elsa.Connections.Management.List;

internal static class PickConnectionsEndpoint
{
    public static void Map(EndpointGroup api) =>
        api.MapUnboundOperation("POST", $"{ConnectionsRoute}/picker", "ConnectionsPicker",
                typeof(ConnectionPickerResponse), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, WorkflowDesignRead, ConnectionsPermissions.Manage);

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        var request = await ReadBodyAsync<ConnectionPickerRequest>(context);
        if (request is null)
            return;

        var items = await context.RequestServices.GetRequiredService<ListConnections>().HandleAsync(tenantId, new ConnectionQuery
        {
            Search = request.Search,
            TypeName = request.TypeName,
            PageSize = 50
        }, context.RequestAborted);
        await Json(new ConnectionPickerResponse { Items = items }).ExecuteAsync(context);
    }
}
