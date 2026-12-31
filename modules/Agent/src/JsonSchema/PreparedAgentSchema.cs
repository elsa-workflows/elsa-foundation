using System.Globalization;
using System.Text.Json;
using Json.Schema;
using EngineSchema = Json.Schema.JsonSchema;

namespace Elsa.Agent.JsonSchema;

internal sealed class PreparedAgentSchema(JsonElement schema, EngineSchema engine)
{
    public JsonElement Schema { get; } = schema.Clone();

    public IReadOnlyList<AgentSchemaProblem> Validate(JsonElement instance)
    {
        try
        {
            AgentJsonBounds.Check(instance, AgentSchemaValidator.MaximumValueBytes, AgentSchemaValidator.MaximumValueNodes);
            var result = engine.Evaluate(instance, new EvaluationOptions { OutputFormat = OutputFormat.Flag, Culture = CultureInfo.InvariantCulture });
            return result.IsValid ? [] : [new("$", "agent.value.invalid", "The value does not match the declared schema.")];
        }
        catch (AgentSchemaException exception)
        {
            return [new(exception.Path, exception.Code, exception.Message)];
        }
        catch (Exception exception) when (exception is JsonException or JsonSchemaException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return [new("$", "agent.value.invalid", "The value cannot be evaluated under the declared schema profile.")];
        }
    }
}
