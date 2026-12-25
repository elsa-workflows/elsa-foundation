using Elsa.Api.AspNetCore;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Types;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Connections.ConnectionsHttp;

namespace Elsa.Connections.Management.Test;

internal static class TestConnectionEndpoint
{
    public static void Map(EndpointGroup api) =>
        api.MapUnboundOperation("POST", $"{ConnectionRoute}/test", "ConnectionsTest",
                typeof(ConnectionTestResult), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, ConnectionsPermissions.Test);

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        try
        {
            var result = await context.RequestServices.GetRequiredService<TestConnection>().HandleAsync(tenantId, RouteName(context), context.RequestAborted);
            await Json(result).ExecuteAsync(context);
        }
        catch (Exception exception)
        {
            if (!await WriteMappedErrorAsync(context, exception))
                throw;
        }
    }
}
