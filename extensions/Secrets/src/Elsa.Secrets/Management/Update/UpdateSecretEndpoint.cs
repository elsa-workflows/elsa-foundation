using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Secrets.SecretsHttp;

namespace Elsa.Secrets.Management.Update;

internal static class UpdateSecretEndpoint
{
    public static void Map(EndpointGroup api)
    {
        api.MapUnboundOperation("PUT", SecretRoute, "SecretsUpdate",
                typeof(SecretMetadata), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, SecretsPermissions.Write)
            .AddOpenApiOperationTransformer((operation, context, cancellationToken) =>
                ConfigureLegacyOpenApiAsync(operation, context, typeof(UpdateSecretApiRequest), ["application/json"], cancellationToken));
    }

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        var request = await ReadBodyAsync<UpdateSecretApiRequest>(context);
        if (request is null)
            return;

        var result = await context.RequestServices.GetRequiredService<UpdateSecret>().HandleAsync(tenantId, RouteName(context), request.DisplayName, request.Description, context.RequestAborted);
        await Json(result).ExecuteAsync(context);
    }
}
