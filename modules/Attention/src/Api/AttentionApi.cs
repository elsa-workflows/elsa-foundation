using Microsoft.AspNetCore.Routing;
using MinimalEndpoints;

namespace Elsa.Attention.Api;

internal static class AttentionApi
{
    internal const string OwnerId = "Elsa.Attention.Api";

    public static void MapAttentionApi(IEndpointRouteBuilder endpoints) =>
        endpoints.MapEndpointGroup(OwnerId, AttentionJsonContext.WireContext, jsonContentType: "application/json")
            .MapEndpointsFrom(typeof(AttentionApi).Assembly);
}
