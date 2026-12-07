using System.Text.Json;
using System.Text.Json.Serialization;
using MinimalEndpoints;
using Microsoft.AspNetCore.Routing;

namespace Elsa.Activities.Http.Endpoints;

internal static class HttpActivitiesApi
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapEndpointGroup("Elsa.Activities.Http", HttpActivitiesJsonContext.Default, jsonContentType: "application/json");
        group.MapEndpointsFrom(typeof(HttpActivitiesApi).Assembly);
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(WorkflowHttpAddressResponse))]
internal partial class HttpActivitiesJsonContext : JsonSerializerContext
{
}
