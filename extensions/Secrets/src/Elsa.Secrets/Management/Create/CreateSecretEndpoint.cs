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

namespace Elsa.Secrets.Management.Create;

internal static class CreateSecretEndpoint
{
    public static void Map(EndpointGroup api)
    {
        // The legacy endpoint returns 201 at runtime but advertises 200 in OpenAPI; preserve both contracts.
        api.MapUnboundOperation("POST", SecretsRoute, "SecretsCreate",
                typeof(SecretMetadata), StatusCodes.Status201Created, StatusCodes.Status200OK, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, SecretsPermissions.Write)
            .AddOpenApiOperationTransformer((operation, context, cancellationToken) =>
                ConfigureLegacyOpenApiAsync(operation, context, typeof(CreateSecretRequest), ["application/json"], cancellationToken));
    }

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        var request = await ReadBodyAsync<CreateSecretRequest>(context);
        if (request is null)
            return;

        try
        {
            var result = await context.RequestServices.GetRequiredService<CreateSecret>().HandleAsync(tenantId, request, context.RequestAborted);
            await Json(result, StatusCodes.Status201Created).ExecuteAsync(context);
        }
        catch (SecretNameInUseException)
        {
            await Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Secret name already in use",
                detail: "A secret with the same name already exists.").ExecuteAsync(context);
        }
    }
}
