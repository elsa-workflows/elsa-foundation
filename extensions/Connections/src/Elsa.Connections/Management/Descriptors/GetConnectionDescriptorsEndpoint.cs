using Elsa.Api.AspNetCore;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Connections.ConnectionsHttp;

namespace Elsa.Connections.Management.Descriptors;

internal static class GetConnectionDescriptorsEndpoint
{
    public static void Map(EndpointGroup api) =>
        api.MapUnboundOperation("GET", $"{ConnectionsRoute}/descriptors", "ConnectionsDescriptors",
                typeof(ConnectionDescriptorsResponse), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, WorkflowDesignRead, ConnectionsPermissions.Manage);

    private static async Task HandleAsync(HttpContext context)
    {
        var types = context.RequestServices.GetRequiredService<IConnectionTypeRegistry>().List()
            .Select(provider => provider.Descriptor).ToArray();
        var schemes = context.RequestServices.GetRequiredService<IAuthenticationSchemeRegistry>().List()
            .Select(provider => provider.Descriptor).ToArray();
        await Json(new ConnectionDescriptorsResponse { Types = types, Schemes = schemes }).ExecuteAsync(context);
    }
}
