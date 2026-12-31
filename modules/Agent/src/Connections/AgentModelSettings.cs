using System.Text.Json;
using Elsa.Serialization.Core;

namespace Elsa.Agent.Connections;

/// <summary>The settings an agent can give its model: only the temperature, and only if the connection supports it.</summary>
internal static class AgentModelSettings
{
    public static readonly JsonElement Schema = JsonSerializer.SerializeToElement(new
    {
        type = "object", additionalProperties = false,
        properties = new { temperature = new { type = "number", minimum = 0, maximum = 1 } }
    }, JsonBaseline.Options);

    public static readonly JsonElement EmptySchema = JsonSerializer.SerializeToElement(new { type = "object", additionalProperties = false, properties = new { } }, JsonBaseline.Options);

    public static float? ReadTemperature(JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object) throw AgentConnectionProfile.Unavailable();
        float? temperature = null;
        var count = 0;
        foreach (var property in settings.EnumerateObject())
        {
            if (++count > 1 || property.Name != "temperature" || !property.Value.TryGetSingle(out var value) || !float.IsFinite(value) || value is < 0 or > 1) throw AgentConnectionProfile.Unavailable();
            temperature = value;
        }
        return temperature;
    }
}
