using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Secrets.SecretsHttp;

namespace Elsa.Secrets.Management.Rotate;

internal static class RotateSecretEndpoint
{
    public static void Map(EndpointGroup api)
    {
        api.MapUnboundOperation("POST", $"{SecretRoute}/rotate", "SecretsRotate",
                typeof(SecretMetadata), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, SecretsPermissions.UpdateValue)
            .AddOpenApiOperationTransformer((operation, context, cancellationToken) =>
                ConfigureLegacyOpenApiAsync(operation, context, typeof(RotateSecretApiRequest), ["application/json"], cancellationToken));
    }

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        var request = await ReadBodyAsync<RotateSecretApiRequest>(context);
        if (request is null)
            return;

        var result = await context.RequestServices.GetRequiredService<RotateSecret>().HandleAsync(tenantId, RouteName(context), new RotateSecretRequest
        {
            Value = request.Value,
            ConfigurationKey = request.ConfigurationKey,
            ExpiresAt = request.ExpiresAt,
            Metadata = request.Metadata
        }, context.RequestAborted);
        await Json(result).ExecuteAsync(context);
    }
}
