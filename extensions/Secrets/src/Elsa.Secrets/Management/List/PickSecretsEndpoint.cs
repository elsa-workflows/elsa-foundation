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

internal static class PickSecretsEndpoint
{
    public static void Map(EndpointGroup api)
    {
        api.MapUnboundOperation("POST", $"{SecretsRoute}/picker", "SecretsPicker",
                typeof(SecretPickerResponse), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, SecretsPermissions.Read)
            .AddOpenApiOperationTransformer((operation, context, cancellationToken) =>
                ConfigureLegacyOpenApiAsync(operation, context, typeof(SecretPickerRequest), ["application/json"], cancellationToken));
    }

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        var request = await ReadBodyAsync<SecretPickerRequest>(context);
        if (request is null)
            return;

        var page = await context.RequestServices.GetRequiredService<ListSecrets>().HandleAsync(tenantId, new SecretQuery
        {
            Search = request.Search,
            TypeNames = request.TypeNames,
            StoreNames = request.StoreNames,
            Scope = request.Scope,
            ActiveOnly = request.ActiveOnly,
            PageSize = 50
        }, context.RequestAborted);
        await Json(new SecretPickerResponse { Items = page.Items, CanCreateInline = true }).ExecuteAsync(context);
    }
}
