using Elsa.Api.AspNetCore;
using Elsa.Connections.Core;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Connections.ConnectionsHttp;

namespace Elsa.Connections.Management.Update;

internal static class UpdateConnectionEndpoint
{
    public static void Map(EndpointGroup api) =>
        api.MapUnboundOperation("PUT", ConnectionRoute, "ConnectionsUpdate",
                typeof(ConnectionMetadata), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, ConnectionsPermissions.Manage);

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        var request = await ReadBodyAsync<UpdateConnectionRequest>(context);
        if (request is null)
            return;

        try
        {
            var result = await context.RequestServices.GetRequiredService<UpdateConnection>().HandleAsync(tenantId, RouteName(context), request, context.RequestAborted);
            await (result is null ? Results.NotFound() : Json(result)).ExecuteAsync(context);
        }
        catch (Exception exception)
        {
            if (!await WriteMappedErrorAsync(context, exception))
                throw;
        }
    }
}
