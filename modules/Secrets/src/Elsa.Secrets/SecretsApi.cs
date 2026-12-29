using Microsoft.AspNetCore.Routing;
using MinimalEndpoints;

namespace Elsa.Secrets;

internal static class SecretsApi
{
    internal const string OwnerId = "Elsa.Secrets.Api";

    public static void MapSecretsApi(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapEndpointGroup(OwnerId, SecretsJsonContext.WireContext, jsonContentType: "application/json")
            .MapEndpointsFrom(typeof(SecretsApi).Assembly);
    }
}
