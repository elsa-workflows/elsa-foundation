using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Agent.JsonSchema;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;

namespace Elsa.Agent.Design;

/// <summary>Applies an author's constraint to the schema of a type. A constraint may narrow the type, never widen it.</summary>
internal sealed class AgentConstraints(AgentSchemaValidator validator)
{
    public JsonObject Merge(JsonObject baseline, JsonObject constraint, string path)
    {
        var result = (JsonObject)baseline.DeepClone();
        if (constraint["type"] is { } targetType && baseline["type"] is { } sourceType)
        {
            var source = Types(sourceType);
            if (Types(targetType).Any(x => !source.Contains(x) && !(x == "integer" && source.Contains("number"))))
                throw Refinement(path);
        }
        foreach (var pair in constraint)
        {
            if (pair.Key == "$schema") continue;
            var effectiveTypes = (constraint["type"] ?? result["type"]) is { } declared ? Types(declared) : null;
            var applicable = pair.Key switch
            {
                "minLength" or "maxLength" => new[] { "string" },
                "minimum" or "maximum" or "exclusiveMinimum" or "exclusiveMaximum" or "multipleOf" => ["number", "integer"],
                "items" or "minItems" or "maxItems" => ["array"],
                "properties" or "required" or "additionalProperties" or "minProperties" or "maxProperties" => ["object"],
                _ => []
            };
            if (effectiveTypes is not null && applicable.Length != 0 && !applicable.Any(effectiveTypes.Contains)) throw Refinement(path);
            if (pair.Key is "minimum" or "exclusiveMinimum" && baseline["minimum"] is { } minimum &&
                !Within("minimum", minimum, pair.Value)) throw Refinement(path);
            if (pair.Key is "maximum" or "exclusiveMaximum" && baseline["maximum"] is { } maximum &&
                !Within("maximum", maximum, pair.Value)) throw Refinement(path);
            if (pair.Key is "items" or "additionalProperties" && baseline[pair.Key] is JsonObject nested)
            {
                if (pair.Value is JsonValue boolean && boolean.TryGetValue<bool>(out var allowed))
                {
                    if (allowed) throw Refinement(path);
                    result[pair.Key] = false;
                }
                else if (pair.Value is JsonObject next) result[pair.Key] = Merge(nested, next, path);
                else throw Refinement(path);
            }
            else if (pair.Key == "properties" && pair.Value is JsonObject properties && baseline["additionalProperties"] is JsonObject item)
            {
                var mapped = new JsonObject();
                foreach (var property in properties)
                    mapped[property.Key] = property.Value is JsonObject value ? Merge(item, value, path) : throw Refinement(path);
                result[pair.Key] = mapped;
            }
            else result[pair.Key] = pair.Value?.DeepClone();
        }
        ValidateRefinement(result, path);
        return result;
    }

    private void ValidateRefinement(JsonObject schema, string path)
    {
        foreach (var lower in new[] { "minimum", "exclusiveMinimum" })
        foreach (var upper in new[] { "maximum", "exclusiveMaximum" })
        {
            if (schema[lower] is not { } min || schema[upper] is not { } max) continue;
            if (!Within("minimum", min, max) ||
                (lower == "exclusiveMinimum" || upper == "exclusiveMaximum") && Within("maximum", min, max))
                throw Refinement(path);
        }
        foreach (var (lower, upper) in new[] { ("minimum", "maximum"), ("minLength", "maxLength"), ("minItems", "maxItems"), ("minProperties", "maxProperties") })
            if (schema[lower] is { } min && schema[upper] is { } max && !Within("minimum", min, max)) throw Refinement(path);
        var prepared = validator.Prepare(JsonSerializer.SerializeToElement(schema, JsonBaseline.Options));
        if (prepared.Schema is null) throw Refinement(path);
        if (schema["enum"] is JsonArray enumeration)
            foreach (var item in enumeration)
                if (prepared.Schema.Validate(JsonSerializer.SerializeToElement(item, JsonBaseline.Options)).Count != 0) throw Refinement(path);
        if (schema.TryGetPropertyValue("const", out var constant) &&
            prepared.Schema.Validate(JsonSerializer.SerializeToElement(constant, JsonBaseline.Options)).Count != 0) throw Refinement(path);
    }

    /// <summary>Checks that every value a constraint names can be converted to the declared type.</summary>
    public static void ValidateNativeValues(JsonObject schema, TypeReference type, bool nullable, string path)
    {
        bool Representable(JsonNode? node)
        {
            var value = JsonSerializer.SerializeToElement(node, JsonBaseline.Options);
            return value.ValueKind == JsonValueKind.Null ? nullable : AgentWireTypes.CanConvert(value, type.Alias, type.CollectionKind);
        }
        if (schema["enum"] is JsonArray enumeration && enumeration.Any(x => !Representable(x))) throw Refinement(path);
        if (schema.TryGetPropertyValue("const", out var constant) && !Representable(constant)) throw Refinement(path);
        if (type.CollectionKind is CollectionKind.Array or CollectionKind.List or CollectionKind.Dictionary)
        {
            var itemType = new TypeReference(type.Alias);
            var itemNullable = AgentWireTypes.IsAnyJson(type.Alias);
            var keyword = type.CollectionKind == CollectionKind.Dictionary ? "additionalProperties" : "items";
            if (schema[keyword] is JsonObject item) ValidateNativeValues(item, itemType, itemNullable, path);
            if (type.CollectionKind == CollectionKind.Dictionary && schema["properties"] is JsonObject properties)
                foreach (var property in properties)
                    if (property.Value is JsonObject value) ValidateNativeValues(value, itemType, itemNullable, path);
        }
    }

    private static HashSet<string> Types(JsonNode node) => node is JsonArray array
        ? array.Select(x => x!.GetValue<string>()).ToHashSet(StringComparer.Ordinal)
        : new([node.GetValue<string>()], StringComparer.Ordinal);

    private bool Within(string keyword, JsonNode bound, JsonNode? value)
    {
        // Let the pinned engine compare JSON numbers exactly; double rounding can widen Int64 by one.
        var guard = validator.Prepare(JsonSerializer.SerializeToElement(new JsonObject { [keyword] = bound.DeepClone() }, JsonBaseline.Options));
        return guard.Schema is not null && guard.Schema.Validate(JsonSerializer.SerializeToElement(value, JsonBaseline.Options)).Count == 0;
    }

    public static AgentSchemaException Refinement(string path) => new(path, "agent.schema.refinement", "The constraint must be a compatible refinement of the public type.");
}
