using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Attention.Core;
using Elsa.Serialization.Core;

namespace Elsa.Attention.Api;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(AttentionAggregationResult))]
internal partial class AttentionJsonContext : JsonSerializerContext
{
    internal static AttentionJsonContext WireContext { get; } = new(CreateWireOptions());

    private static JsonSerializerOptions CreateWireOptions()
    {
        var options = JsonBaseline.CreateCopy();
        StrictDateTimeConverters.Configure(options, apiMode: true);
        options.Converters.Add(new JsonStringEnumConverter<AttentionContributorStatus>(JsonNamingPolicy.CamelCase));
        options.Converters.Add(new JsonStringEnumConverter<AttentionSeverity>(JsonNamingPolicy.CamelCase));
        options.Converters.Add(new JsonStringEnumConverter<AttentionSensitivity>(JsonNamingPolicy.CamelCase));
        return options;
    }
}
