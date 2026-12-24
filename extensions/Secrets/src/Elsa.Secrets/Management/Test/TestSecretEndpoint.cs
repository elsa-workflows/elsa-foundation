using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Stores;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using static Elsa.Secrets.SecretsHttp;

namespace Elsa.Secrets.Management.Test;

internal static class TestSecretEndpoint
{
    public static void Map(EndpointGroup api)
    {
        api.MapUnboundOperation("POST", $"{SecretRoute}/test", "SecretsTest",
                typeof(SecretTestResult), StatusCodes.Status200OK, null, HandleAsync, containFailures: false)
            .RequireAnyPermission(PermissionKey.Wildcard, SecretsPermissions.Test)
            .AddOpenApiOperationTransformer((operation, context, cancellationToken) =>
                ConfigureLegacyOpenApiAsync(operation, context, typeof(TestSecretRequest), ["application/json"], cancellationToken));
    }

    private static async Task HandleAsync(HttpContext context)
    {
        var tenantId = await RequireTenantAsync(context);
        if (tenantId is null)
            return;

        var result = await context.RequestServices.GetRequiredService<TestSecret>().HandleAsync(tenantId, RouteName(context), context.RequestAborted);
        await Json(result).ExecuteAsync(context);
    }
}
