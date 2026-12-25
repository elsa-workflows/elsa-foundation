using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;

namespace ElsaScript.Activities;

/// <summary>Applies before automatic discovery and to explicitly adapted public activities.</summary>
public sealed record ActivityExposure(Func<ActivityDescriptor, bool> Allows)
{
    public static ActivityExposure Discoverable { get; } = new(d => d.Presentation.IsDiscoverable);
}

public static class ActivityCatalog
{
    public static void Register(Catalog catalog, IActivityRegistry registry, ActivityExposure exposure,
        bool allowWaiting = false, IReadOnlySet<string>? replaced = null)
    {
        foreach (var registration in registry.All)
        {
            var d = registration.Descriptor;
            if (replaced?.Contains(d.Type) == true || registry.Find(d.Type, d.Version)?.Descriptor.Version != d.Version) continue;
            try
            {
                if (!d.Presentation.IsDiscoverable || !exposure.Allows(d))
                    throw new NotSupportedException("This host does not expose this activity to ElsaScript.");
                if (registration.Unavailable is { } reason) throw new NotSupportedException(reason);
                var item = Describe(d, allowWaiting);
                if (catalog.Exports.Any(e => e.Identity == item.Identity))
                    throw new InvalidOperationException($"Ambiguous ElsaScript export '{item.Identity}'. Exclude one registration or supply a route.");
                catalog.Register(item);
            }
            catch (NotSupportedException error)
            {
                var key = $"{d.Type}@{d.Version}";
                catalog.Unsupported[key] = error.Message;
                var parts = d.Type.Split('.');
                if (parts.Length == 2) catalog.Exclusions.TryAdd((parts[0], Key(parts[1])), error.Message);
            }
        }
    }

    private static Shape TypeOf(string alias, string? collection, bool nullable = false)
    {
        Shape type = alias switch
        {
            "String" => new("String"), "Boolean" => new("Bool"),
            "Int32" or "Int64" => new("Int"), _ => throw new NotSupportedException($"Unsupported type {alias}.")
        };
        type = collection switch
        {
            null or "Single" => type, "Array" or "List" => type.Array(),
            _ => throw new NotSupportedException($"Unsupported collection {collection}.")
        };
        return type with { Optional = nullable };
    }

    public static string Key(string value) => JsonNamingPolicy.CamelCase.ConvertName(value);

    public static Export Describe(ActivityDescriptor d, bool allowWaiting = true)
    {
        if (!allowWaiting && d.Kind != ActivityKind.Leaf)
            throw new NotSupportedException("The durable host automatically binds leaf activities. Supply an explicit route for a waiting activity.");
        if (d.IsTrigger || d.Kind == ActivityKind.Composite || d.AccessesWorkflowState || d.Background != null ||
            d.ValueOutcomes != null || d.WaitsOnTimerOnly || d.Slots.Count != 0 ||
            d.SideEffects != SideEffectProfile.ReplaySafe || d.Inputs.Any(i => i.IsSensitive || i.IsCredential ||
                i.ConnectionType != null || i.WorkflowReference || i.DefaultSyntax != null))
            throw new NotSupportedException("Automatic binding requires a replay-safe activity with ordinary inputs and declared outcomes.");
        foreach (var keys in new[] { d.Inputs.Select(i => Key(i.Key)), d.Outputs.Select(o => Key(o.Key)) })
            if (keys.Any(k => k.Length == 0 || char.IsAsciiDigit(k[0]) || k.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) ||
                keys.Distinct().Count() != keys.Count())
                throw new NotSupportedException("Ambiguous or unsupported field names.");
        var inputs = d.Inputs.ToDictionary(i => Key(i.Key), i => TypeOf(i.Type, i.CollectionKind, i.IsNullable));
        var fields = d.Outputs.ToDictionary(o => Key(o.Key), o => TypeOf(o.Type, o.CollectionKind, o.IsNullable || !o.IsRequired));
        if (d.Outcomes.Count > 1)
        {
            if (fields.ContainsKey("outcome")) throw new NotSupportedException("Reserved outcome field.");
            fields.Add("outcome", Shape.Choice([.. d.Outcomes]));
        }
        var scalar = d.Outputs.Count == 0 && d.Result != null && d.Result.Type != "Unit"
            ? TypeOf(d.Result.Type, d.Result.CollectionKind) : null;
        if (scalar != null && fields.Count > 0) fields.Add("result", scalar);
        var result = fields.Count > 0 ? Shape.Record(fields) : scalar ?? new("Unit");
        var named = Shape.Record(inputs);
        var optional = d.Inputs.Where(i => !i.Required || i.DefaultValue.HasValue).Select(i => Key(i.Key)).ToArray();
        if (optional.Length > 0) named = named with { Omittable = optional };
        Shape[] args = inputs.Count switch
        {
            0 => [], 1 when optional.Length == 0 => [inputs.Values.Single()], _ => [named]
        };
        var parts = d.Type.Split('.');
        if (parts.Length != 2 || parts.Any(string.IsNullOrWhiteSpace) ||
            parts[0].Any(c => c is '@' or '"' or '\\' || char.IsControl(c)) ||
            char.IsAsciiDigit(parts[1][0]) || parts[1].Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new NotSupportedException("Expected a Module.Activity type name.");
        var description = string.Join(" ", new[] { d.Presentation.Palette?.Description, d.Presentation.Description }
            .Concat(d.Inputs.Select(i => i.Description)).Where(s => s != null));
        var help = new CallHelp(args.Length == 0 ? [] : args[0].Fields != null ? ["inputs"] : [inputs.Keys.Single()],
            description, $"{d.Type} v{d.Version}");
        return new(parts[0], Key(parts[1]), d.Version, new(result,args), help, Activity:d.Type, Contract:Digest(d), NamedInputs:inputs.Count == 0 ? null : named);
    }

    public static string Digest(ActivityDescriptor d) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            d.Type, d.Version, d.Kind, d.Inputs, d.Outputs, d.Result, d.Outcomes, d.SideEffects
        })));

    public static JsonNode? Project(Export item, ActivityDescriptor d, JsonNode? value,
        string? outcome, IReadOnlyList<string>? outcomes)
    {
        JsonNode? Validate(JsonNode? result) => item.Signature.Result.Matches(result) ? result :
            throw new InvalidDataException($"The result of {item.Identity} does not match its contract.");
        if (item.Signature.Result.Fields == null) return Validate(item.Signature.Result.Name == "Unit" ? null : value);
        var output = new JsonObject();
        foreach (var field in d.Outputs)
        {
            var current = value;
            foreach (var key in (field.Path ?? Key(field.Key)).Split('.'))
                current = current?[key];
            output[Key(field.Key)] = current?.DeepClone();
        }
        if (d.Outputs.Count == 0 && item.Signature.Result.Fields.ContainsKey("result")) output["result"] = value;
        if (d.Outcomes.Count > 1)
        {
            var selected = outcomes ?? [outcome ?? "Done"];
            if (selected.Count != 1 || !d.Outcomes.Contains(selected[0]))
                throw new InvalidDataException($"Expected one declared outcome for {d.Type}.");
            output["outcome"] = selected[0];
        }
        return Validate(output);
    }
}
