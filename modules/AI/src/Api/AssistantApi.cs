using Microsoft.AspNetCore.Routing;
using MinimalEndpoints;

namespace Elsa.AI.Api;

/// <summary>Maps the assistant's REST and event-stream endpoints. They behave the same for every model provider.</summary>
internal static class AssistantApi
{
    internal const string OwnerId = "Elsa.AI.Api";

    public static void MapAssistantApi(IEndpointRouteBuilder endpoints) =>
        endpoints.MapEndpointGroup(OwnerId, AssistantJsonContext.WireContext, jsonContentType: "application/json")
            .MapEndpointsFrom(typeof(AssistantApi).Assembly);
}
