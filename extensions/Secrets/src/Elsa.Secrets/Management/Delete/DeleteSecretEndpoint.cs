using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Secrets.SecretsHttp;

namespace Elsa.Secrets.Management.Delete;

internal static class DeleteSecretEndpoint
{
    public static void Map(EndpointGroup api)
    {
        api.MapUnboundOperation("DELETE", SecretRoute, "SecretsDelete",
                null, StatusCodes.Status204NoContent, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, SecretsPermissions.Delete)
            .AddOpenApiOperationTransformer((operation, context, cancellationToken) =>
                ConfigureLegacyOpenApiAsync(operation, context, typeof(DeleteSecretRequest), ["*/*", "application/json"], cancellationToken));
    }

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        var deleted = await context.RequestServices.GetRequiredService<DeleteSecret>().HandleAsync(tenantId, RouteName(context), context.RequestAborted);
        await (deleted ? Results.NoContent() : Results.NotFound()).ExecuteAsync(context);
    }
}
