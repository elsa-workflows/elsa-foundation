using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Secrets.SecretsHttp;

namespace Elsa.Secrets.Management.List;

internal static class ListSecretsEndpoint
{
    public static void Map(EndpointGroup api)
    {
        api.MapUnboundOperation("GET", SecretsRoute, "SecretsList",
                typeof(ListSecretsResponse), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, SecretsPermissions.Read)
            .AddOpenApiOperationTransformer((operation, context, cancellationToken) =>
                ConfigureLegacyOpenApiAsync(operation, context, typeof(SecretQuery), ["*/*", "application/json"], cancellationToken));
    }

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        if (!SecretQueryBinding.TryBind(context.Request.Query, out var query, out var bindingError))
        {
            await SecretQueryBinding.Problem(bindingError).ExecuteAsync(context);
            return;
        }

        var page = await context.RequestServices.GetRequiredService<ListSecrets>().HandleAsync(tenantId, query, context.RequestAborted);
        await Json(ListSecretsResponse.FromPage(page)).ExecuteAsync(context);
    }
}
