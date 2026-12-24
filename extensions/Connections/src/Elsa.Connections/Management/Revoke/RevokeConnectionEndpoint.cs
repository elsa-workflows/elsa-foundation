using Elsa.Api.AspNetCore;
using Elsa.Connections.Core;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Connections.ConnectionsHttp;

namespace Elsa.Connections.Management.Revoke;

internal static class RevokeConnectionEndpoint
{
    public static void Map(EndpointGroup api) =>
        api.MapUnboundOperation("POST", $"{ConnectionRoute}/revoke", "ConnectionsRevoke",
                typeof(ConnectionMetadata), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, ConnectionsPermissions.Manage);

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        try
        {
            var result = await context.RequestServices.GetRequiredService<RevokeConnection>().HandleAsync(tenantId, RouteName(context), context.RequestAborted);
            await (result is null ? Results.NotFound() : Json(result)).ExecuteAsync(context);
        }
        catch (Exception exception)
        {
            if (!await WriteMappedErrorAsync(context, exception))
                throw;
        }
    }
}
