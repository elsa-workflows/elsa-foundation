using System.Text.Json.Nodes;
using Elsa.Agent.JsonSchema;
using Elsa.Primitives.Models;

namespace Elsa.Agent.Design;

/// <summary>The JSON schema of a declared type, before an author's constraints.</summary>
internal static class AgentTypeSchema
{
    public static JsonObject Create(TypeReference type, bool nullable, string path)
    {
        JsonObject scalar = type.Alias switch
        {
            "String" => new() { ["type"] = "string" },
            "Boolean" => new() { ["type"] = "boolean" },
            "Int32" => new() { ["type"] = "integer", ["minimum"] = int.MinValue, ["maximum"] = int.MaxValue },
            "Int64" => new() { ["type"] = "integer", ["minimum"] = long.MinValue, ["maximum"] = long.MaxValue },
            "Double" => new() { ["type"] = "number", ["minimum"] = double.MinValue, ["maximum"] = double.MaxValue },
            "Decimal" => new() { ["type"] = "number", ["minimum"] = decimal.MinValue, ["maximum"] = decimal.MaxValue },
            "DateTime" or "DateTimeOffset" or "TimeSpan" or "Guid" => new() { ["type"] = "string" },
            TypeAliasConvention.AnyAlias or "JsonElement" or "System.Text.Json.JsonElement" => new(),
            _ => throw new AgentSchemaException(path, "agent.schema.type", "This type alias is outside the agent JSON profile; use a JSON type or an explicit conversion boundary.")
        };
        var schema = type.CollectionKind switch
        {
            CollectionKind.Single => scalar,
            CollectionKind.Array or CollectionKind.List => new JsonObject { ["type"] = "array", ["items"] = scalar },
            CollectionKind.Dictionary => new JsonObject { ["type"] = "object", ["additionalProperties"] = scalar },
            _ => throw new AgentSchemaException(path, "agent.schema.collection", "This collection shape is outside the agent JSON profile.")
        };
        if (type.CollectionKind == CollectionKind.Single && AgentWireTypes.IsAnyJson(type.Alias))
            schema["type"] = new JsonArray(nullable
                ? ["object", "array", "string", "number", "boolean", "null"]
                : new JsonNode?[] { "object", "array", "string", "number", "boolean" });
        if (nullable && schema["type"] is JsonValue value)
            schema["type"] = new JsonArray(value.GetValue<string>(), "null");
        return schema;
    }
}
