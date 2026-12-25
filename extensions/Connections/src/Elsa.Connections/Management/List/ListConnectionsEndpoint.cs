using System.Globalization;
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

internal static class ListConnectionsEndpoint
{
    public static void Map(EndpointGroup api) =>
        api.MapUnboundOperation("GET", ConnectionsRoute, "ConnectionsList",
                typeof(ListConnectionsResponse), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, WorkflowDesignRead, ConnectionsPermissions.Manage);

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        var query = new ConnectionQuery
        {
            Search = Value(context.Request.Query, "search"),
            TypeName = Value(context.Request.Query, "typeName"),
            AuthScheme = Value(context.Request.Query, "authScheme"),
            PageSize = ParsePageSize(Value(context.Request.Query, "pageSize"))
        };
        var items = await context.RequestServices.GetRequiredService<ListConnections>().HandleAsync(tenantId, query, context.RequestAborted);
        await Json(new ListConnectionsResponse { Items = items }).ExecuteAsync(context);
    }

    private static int ParsePageSize(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) && size > 0
            ? size
            : 50;
}
