using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Secrets.SecretsHttp;

namespace Elsa.Secrets.Management.Revoke;

internal static class RevokeSecretEndpoint
{
    public static void Map(EndpointGroup api)
    {
        api.MapUnboundOperation("POST", $"{SecretRoute}/revoke", "SecretsRevoke",
                typeof(SecretMetadata), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, SecretsPermissions.Delete)
            .AddOpenApiOperationTransformer((operation, context, cancellationToken) =>
                ConfigureLegacyOpenApiAsync(operation, context, typeof(RevokeSecretRequest), ["application/json"], cancellationToken));
    }

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        var result = await context.RequestServices.GetRequiredService<RevokeSecret>().HandleAsync(tenantId, RouteName(context), context.RequestAborted);
        await (result is null ? Results.NotFound() : Json(result)).ExecuteAsync(context);
    }
}
