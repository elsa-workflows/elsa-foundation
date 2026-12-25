using Elsa.Api.AspNetCore;
using Elsa.Connections.Core;
using Elsa.Connections.Core.OAuth;
using Elsa.Connections.Core.Persistence;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MinimalEndpoints;
using static Elsa.Connections.ConnectionsHttp;

namespace Elsa.Connections.OAuth;

internal static class BeginOAuthAuthorizationEndpoint
{
    public static void Map(EndpointGroup api) =>
        api.MapUnboundOperation("POST", $"{ConnectionRoute}/oauth/authorize", "ConnectionsOAuthAuthorize",
                typeof(OAuthAuthorizeUrlResponse), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, ConnectionsPermissions.Manage);

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        var options = context.RequestServices.GetRequiredService<IOptions<ConnectionsOptions>>().Value;
        if (string.IsNullOrWhiteSpace(options.PublicBaseUrl))
        {
            await Error("Elsa:Connections:PublicBaseUrl must be configured before authorization can begin.", StatusCodes.Status400BadRequest).ExecuteAsync(context);
            return;
        }

        var name = RouteName(context);
        var connection = await context.RequestServices.GetRequiredService<IConnectionRepository>()
            .FindAsync(tenantId, ConnectionName.Normalize(name), context.RequestAborted);
        if (connection is null)
        {
            await Results.NotFound().ExecuteAsync(context);
            return;
        }

        var request = new OAuthAuthorizeBeginRequest(tenantId, name);
        try
        {
            foreach (var handler in context.RequestServices.GetServices<IOAuthAuthorizeBeginHandler>())
            {
                var begun = await handler.TryBeginAsync(request, context.RequestAborted);
                if (begun is null)
                    continue;

                await Json(new OAuthAuthorizeUrlResponse { AuthorizationUrl = begun.AuthorizationUrl }).ExecuteAsync(context);
                return;
            }
        }
        catch (Exception exception)
        {
            if (await WriteMappedErrorAsync(context, exception))
                return;
            if (exception is InvalidOperationException invalid)
            {
                await Error(invalid.Message, StatusCodes.Status400BadRequest).ExecuteAsync(context);
                return;
            }

            throw;
        }

        await Error("No authentication scheme started authorization for this connection.", StatusCodes.Status400BadRequest).ExecuteAsync(context);
    }
}
