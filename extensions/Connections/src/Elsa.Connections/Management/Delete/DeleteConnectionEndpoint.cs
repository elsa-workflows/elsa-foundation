using Elsa.Api.AspNetCore;
using Elsa.Connections.Core;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Connections.ConnectionsHttp;

namespace Elsa.Connections.Management.Delete;

internal static class DeleteConnectionEndpoint
{
    public static void Map(EndpointGroup api) =>
        api.MapUnboundOperation("DELETE", ConnectionRoute, "ConnectionsDelete",
                null, StatusCodes.Status204NoContent, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, ConnectionsPermissions.Manage);

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        try
        {
            var deleted = await context.RequestServices.GetRequiredService<DeleteConnection>().HandleAsync(tenantId, RouteName(context), context.RequestAborted);
            await (deleted ? Results.NoContent() : Results.NotFound()).ExecuteAsync(context);
        }
        catch (Exception exception)
        {
            if (!await WriteMappedErrorAsync(context, exception))
                throw;
        }
    }
}
