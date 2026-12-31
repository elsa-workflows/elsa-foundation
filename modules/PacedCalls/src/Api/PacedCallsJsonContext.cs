using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.PacedCalls.Api.Gates;
using Elsa.PacedCalls.Api.WaitingCalls;
using Elsa.Serialization.Core;

namespace Elsa.PacedCalls.Api;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(EndpointsResponse))]
[JsonSerializable(typeof(WaitingCallsPage))]
[JsonSerializable(typeof(RejectCallRequest))]
internal sealed partial class PacedCallsJsonContext : JsonSerializerContext
{
    public static PacedCallsJsonContext WireContext { get; } = new(CreateWireOptions());

    private static JsonSerializerOptions CreateWireOptions()
    {
        var options = JsonBaseline.CreateCopy();
        StrictDateTimeConverters.Configure(options, apiMode: true);
        return options;
    }
}
