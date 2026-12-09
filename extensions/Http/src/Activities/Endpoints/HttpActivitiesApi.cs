using System.Text.Json;
using System.Text.Json.Serialization;
using MinimalEndpoints;
using Microsoft.AspNetCore.Routing;

namespace Elsa.Activities.Http.Endpoints;

internal static class HttpActivitiesApi
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapEndpointGroup("Elsa.Activities.Http", HttpActivitiesJsonContext.WireContext, jsonContentType: "application/json");
        group.MapEndpointsFrom(typeof(HttpActivitiesApi).Assembly);
    }
}

// Spec 1207: the wire options are the JSON baseline, bound through WireContext.
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(WorkflowHttpAddressResponse))]
internal partial class HttpActivitiesJsonContext : JsonSerializerContext
{
    internal static HttpActivitiesJsonContext WireContext { get; } = new(CreateWireOptions());

    private static System.Text.Json.JsonSerializerOptions CreateWireOptions()
    {
        var options = Elsa.Serialization.Core.JsonBaseline.CreateCopy();
        Elsa.Serialization.Core.StrictDateTimeConverters.Configure(options, apiMode: true);
        return options;
    }
}
