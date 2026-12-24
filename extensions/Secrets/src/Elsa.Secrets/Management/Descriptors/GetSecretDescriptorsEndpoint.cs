using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Scopes;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Secrets.SecretsHttp;

namespace Elsa.Secrets.Management.Descriptors;

internal static class GetSecretDescriptorsEndpoint
{
    public static void Map(EndpointGroup api)
    {
        api.MapUnboundOperation("GET", $"{SecretsRoute}/descriptors", "SecretsDescriptors",
                typeof(SecretDescriptorsResponse), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, SecretsPermissions.Read);
    }

    private static async Task HandleAsync(HttpContext context)
    {
        var types = context.RequestServices.GetRequiredService<ISecretTypeRegistry>().List().ToArray();
        var stores = context.RequestServices.GetRequiredService<ISecretStoreRegistry>().List()
            .Select(store => store.Descriptor).ToArray();
        var scopes = context.RequestServices.GetRequiredService<ISecretScopeRegistry>().List().ToArray();
        await Json(new SecretDescriptorsResponse { Types = types, Stores = stores, Scopes = scopes }).ExecuteAsync(context);
    }
}
