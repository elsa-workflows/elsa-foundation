using System.Text.Json;
using System.Text.Json.Nodes;

namespace Elsa.Agent.JsonSchema;

/// <summary>Replaces the local references of a schema by what they point at, and refuses what the profile does not support.</summary>
internal sealed class AgentSchemaExpander(JsonElement root)
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "$schema", "$defs", "$ref", "type", "properties", "required", "additionalProperties", "items",
        "minItems", "maxItems", "minLength", "maxLength", "minimum", "maximum", "exclusiveMinimum",
        "exclusiveMaximum", "multipleOf", "enum", "const", "title", "description", "default",
        "minProperties", "maxProperties"
    };

    private readonly HashSet<string> _references = new(StringComparer.Ordinal);
    private int _remaining = AgentSchemaValidator.MaximumSchemaNodes;

    public JsonNode? Expand() => Expand(root, "$", 0);

    private JsonNode? Expand(JsonElement schema, string path, int depth)
    {
        if (depth > AgentSchemaValidator.MaximumDepth || --_remaining < 0)
            throw new AgentSchemaException(path, "agent.schema.limit", "The expanded schema exceeds the profile limits.");
        if (schema.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return JsonValue.Create(schema.GetBoolean());
        if (schema.ValueKind != JsonValueKind.Object)
            throw new AgentSchemaException(path, "agent.schema.invalid", "A schema must be an object or boolean.");

        foreach (var property in schema.EnumerateObject())
            if (!Keywords.Contains(property.Name))
                throw new AgentSchemaException(AgentJsonPath.Append(path, property.Name), "agent.schema.keyword", "This schema keyword is not supported by the profile.");

        // Validate unused definitions too. References are resolved locally and removed before the engine sees them.
        if (schema.TryGetProperty("$defs", out var definitions))
        {
            if (definitions.ValueKind != JsonValueKind.Object)
                throw new AgentSchemaException(AgentJsonPath.Append(path, "$defs"), "agent.schema.invalid", "Definitions must be an object.");
            foreach (var definition in definitions.EnumerateObject())
                Expand(definition.Value, AgentJsonPath.Append(AgentJsonPath.Append(path, "$defs"), definition.Name), depth + 1);
        }
        if (schema.TryGetProperty("$schema", out var dialect) &&
            (dialect.ValueKind != JsonValueKind.String || dialect.GetString() != AgentSchemaValidator.DialectUri))
            throw new AgentSchemaException(AgentJsonPath.Append(path, "$schema"), "agent.schema.dialect", "Only the declared draft 2020-12 dialect is supported.");

        if (schema.TryGetProperty("$ref", out var reference))
        {
            if (reference.ValueKind != JsonValueKind.String || reference.GetString() is not { } pointer ||
                !(pointer == "#" || pointer.StartsWith("#/", StringComparison.Ordinal)))
                throw new AgentSchemaException(AgentJsonPath.Append(path, "$ref"), "agent.schema.reference", "Only local JSON Pointer references are supported.");
            if (schema.EnumerateObject().Any(x => x.Name is not ("$ref" or "$defs" or "$schema" or "title" or "description")))
                throw new AgentSchemaException(path, "agent.schema.reference-sibling", "Validation keywords beside a reference are unsupported in this profile.");
            if (!_references.Add(pointer))
                throw new AgentSchemaException(path, "agent.schema.reference-cycle", "Cyclic schema references are unsupported in this profile.");
            try { return Expand(Resolve(pointer, path), path, depth + 1); }
            finally { _references.Remove(pointer); }
        }

        var result = new JsonObject();
        foreach (var property in schema.EnumerateObject())
        {
            var memberPath = AgentJsonPath.Append(path, property.Name);
            switch (property.Name)
            {
                case "$defs":
                    break;
                case "properties":
                    if (property.Value.ValueKind != JsonValueKind.Object)
                        throw new AgentSchemaException(memberPath, "agent.schema.invalid", "Properties must be an object.");
                    var properties = new JsonObject();
                    foreach (var member in property.Value.EnumerateObject())
                        properties[member.Name] = Expand(member.Value, AgentJsonPath.Append(memberPath, member.Name), depth + 1);
                    result[property.Name] = properties;
                    break;
                case "items":
                case "additionalProperties":
                    result[property.Name] = Expand(property.Value, memberPath, depth + 1);
                    break;
                default:
                    result[property.Name] = JsonNode.Parse(property.Value.GetRawText());
                    break;
            }
        }
        return result;
    }

    private JsonElement Resolve(string reference, string path)
    {
        var current = root;
        if (reference == "#") return current;
        foreach (var segment in reference[2..].Split('/'))
        {
            // Percent-encoded URI fragments and malformed escapes are explicitly outside this profile.
            if (segment.Contains('%') || segment.Replace("~0", "", StringComparison.Ordinal).Replace("~1", "", StringComparison.Ordinal).Contains('~'))
                throw new AgentSchemaException(path, "agent.schema.reference", "The local reference encoding is unsupported.");
            var key = segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(key, out var next))
                throw new AgentSchemaException(path, "agent.schema.reference", "The local reference does not identify a schema.");
            current = next;
        }
        return current;
    }
}
