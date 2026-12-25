using Elsa.Api.AspNetCore;
using Elsa.Connections.Core;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MinimalEndpoints;
using static Elsa.Connections.ConnectionsHttp;

namespace Elsa.Connections.OAuth;

internal static class GetOAuthRedirectUriEndpoint
{
    public static void Map(EndpointGroup api) =>
        api.MapUnboundOperation("GET", $"{ConnectionRoute}/oauth-redirect-uri", "ConnectionsOAuthRedirectUri",
                typeof(OAuthRedirectUriResponse), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, ConnectionsPermissions.Manage);

    private static async Task HandleAsync(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptions<ConnectionsOptions>>().Value;
        if (string.IsNullOrWhiteSpace(options.PublicBaseUrl))
        {
            await Error("Elsa:Connections:PublicBaseUrl must be configured before an OAuth redirect URI can be issued.", StatusCodes.Status400BadRequest).ExecuteAsync(context);
            return;
        }

        var origin = options.PublicBaseUrl.TrimEnd('/');
        await Json(new OAuthRedirectUriResponse { RedirectUri = origin + ConnectionsApi.OAuthCallbackPath }).ExecuteAsync(context);
    }
}
