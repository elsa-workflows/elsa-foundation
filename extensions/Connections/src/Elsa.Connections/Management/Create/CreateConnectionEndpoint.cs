using Elsa.Api.AspNetCore;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Connections.ConnectionsHttp;

namespace Elsa.Connections.Management.Create;

internal static class CreateConnectionEndpoint
{
    public static void Map(EndpointGroup api) =>
        api.MapUnboundOperation("POST", ConnectionsRoute, "ConnectionsCreate",
                typeof(ConnectionMetadata), StatusCodes.Status201Created, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, ConnectionsPermissions.Manage);

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        var request = await ReadBodyAsync<CreateConnectionRequest>(context);
        if (request is null)
            return;

        try
        {
            var result = await context.RequestServices.GetRequiredService<CreateConnection>().HandleAsync(tenantId, request, context.RequestAborted);
            await Json(result, StatusCodes.Status201Created).ExecuteAsync(context);
        }
        catch (Exception exception)
        {
            if (!await WriteMappedErrorAsync(context, exception))
                throw;
        }
    }
}
