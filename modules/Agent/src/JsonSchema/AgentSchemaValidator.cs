using System.Text.Json;
using Json.Schema;
using EngineSchema = Json.Schema.JsonSchema;

namespace Elsa.Agent.JsonSchema;

/// <summary>A finite JSON profile. Unsupported vocabulary is refused rather than silently ignored.</summary>
internal sealed class AgentSchemaValidator
{
    public const string DialectUri = "https://json-schema.org/draft/2020-12/schema";
    public const int MaximumSchemaBytes = 65_536;
    public const int MaximumValueBytes = 1_048_576;
    public const int MaximumSchemaNodes = 2_048;
    public const int MaximumValueNodes = 16_384;
    public const int MaximumDepth = 32;

    public AgentSchemaPreparation Prepare(JsonElement schema)
    {
        try
        {
            AgentJsonBounds.Check(schema, MaximumSchemaBytes, MaximumSchemaNodes);
            var expanded = new AgentSchemaExpander(schema).Expand();
            var json = JsonSerializer.SerializeToElement(expanded, Elsa.Serialization.Core.JsonBaseline.Options);
            AgentJsonBounds.Check(json, MaximumSchemaBytes, MaximumSchemaNodes);
            var built = EngineSchema.Build(json, new BuildOptions
            {
                Dialect = Dialect.Draft202012,
                SchemaRegistry = new()
            });
            return new(new PreparedAgentSchema(json, built), []);
        }
        catch (AgentSchemaException exception)
        {
            return new(null, [new(exception.Path, exception.Code, exception.Message)]);
        }
        catch (Exception exception) when (exception is JsonException or JsonSchemaException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // Library messages can contain schema or instance values. Never expose them as diagnostics.
            return new(null, [new("$", "agent.schema.invalid", "The schema is invalid for the supported JSON profile.")]);
        }
    }
}
