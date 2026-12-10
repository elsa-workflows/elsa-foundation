using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Elsa.Serialization.Core;
using Elsa3.Models;

namespace Elsa3.Mapping.Conversion;

/// <summary>One-time translation of Elsa 3 literals into the target's exact JSON contract.</summary>
internal static class Elsa3LiteralConversion
{
    internal sealed record Note(string Code, string Path, string Message, string Guidance, Elsa3MigrationDiagnosticSeverity Severity);

    internal static JsonElement Rewrite(JsonElement value, Type type, Elsa3ConversionOptions options, Action<Note> report,
        JsonConversionContract? contract = null, string path = "$")
    {
        contract ??= JsonConversionContract.For(type);
        if (ReferenceEquals(contract, JsonConversionContract.Default)) contract = contract.ForNested(type);
        return RewriteCore(value, type, options, report, contract, path, new LiteralConversionContext());
    }

    private static JsonElement RewriteCore(JsonElement value, Type type, Elsa3ConversionOptions options, Action<Note> report,
        JsonConversionContract contract, string path, LiteralConversionContext context)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (value.ValueKind == JsonValueKind.Null || type == typeof(object) || type == typeof(JsonElement) ||
            typeof(System.Text.Json.Nodes.JsonNode).IsAssignableFrom(type)) return value.Clone();
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly))
            return RewriteDate(value, type, options, report, path);
        if (type.IsEnum && value.ValueKind == JsonValueKind.String && Enum.TryParse(type, value.GetString(), true, out var enumeration))
            return JsonSerializer.SerializeToElement(enumeration, type, JsonBaseline.Options);

        var info = context.Options(contract).GetTypeInfo(type);
        if (value.ValueKind == JsonValueKind.Object && info.PolymorphismOptions is { } polymorphism &&
            value.TryGetProperty(polymorphism.TypeDiscriminatorPropertyName, out var discriminator))
        {
            var derived = polymorphism.DerivedTypes.FirstOrDefault(candidate =>
                candidate.TypeDiscriminator is string name && discriminator.ValueKind == JsonValueKind.String && discriminator.GetString() == name ||
                candidate.TypeDiscriminator is int number && discriminator.ValueKind == JsonValueKind.Number && discriminator.TryGetInt32(out var actual) && actual == number);
            if (derived.DerivedType is { } selectedType)
            {
                // A discriminator chooses a shape inside this declared Base/member occurrence.
                // A direct conversion to Derived selects its annotation at its own boundary instead.
                type = selectedType;
                info = context.Options(contract).GetTypeInfo(selectedType);
            }
        }
        if (info.Kind == JsonTypeInfoKind.Dictionary && value.ValueKind == JsonValueKind.Object)
        {
            var elementType = type.GetInterfaces().Append(type).FirstOrDefault(item => item.IsGenericType &&
                item.GetGenericTypeDefinition() is var definition && (definition == typeof(IDictionary<,>) || definition == typeof(IReadOnlyDictionary<,>)))?.GetGenericArguments()[1];
            return elementType is null ? value.Clone() : RewriteObject(value, property =>
                (property.Name, RewriteCore(property.Value, elementType, options, report, context.ChildContract(elementType, contract), MemberPath(path, property.Name), context)));
        }
        if (info.Kind == JsonTypeInfoKind.Enumerable && value.ValueKind == JsonValueKind.Array)
        {
            var elementType = type.IsArray ? type.GetElementType() : type.GetInterfaces().Append(type)
                .FirstOrDefault(item => item.IsGenericType && item.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
            if (elementType is null) return value.Clone();
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartArray();
                var index = 0;
                foreach (var item in value.EnumerateArray())
                    writer.WriteRawValue(RewriteCore(item, elementType, options, report, context.ChildContract(elementType, contract), $"{path}[{index++}]", context).GetRawText());
                writer.WriteEndArray();
            }
            using var document = JsonDocument.Parse(stream.ToArray());
            return JsonCanonicalForm.Equals(value, document.RootElement) ? value.Clone() : document.RootElement.Clone();
        }
        if (info.Kind != JsonTypeInfoKind.Object || value.ValueKind != JsonValueKind.Object)
        {
            if (info.Kind == JsonTypeInfoKind.None && value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                report(CoverageUnavailable(path, type, info.Converter.GetType()));
            return value.Clone();
        }

        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        return RewriteObject(value, property =>
        {
            var exact = info.Properties.FirstOrDefault(member => member.Name == property.Name && !member.IsExtensionData);
            var matches = exact is null ? info.Properties.Where(member => !member.IsExtensionData &&
                member.Name.Equals(property.Name, StringComparison.OrdinalIgnoreCase)).ToArray() : [exact];
            if (matches.Length > 1 || matches.Length == 1 && !usedNames.Add(matches[0].Name))
                throw new LiteralRefusal(Elsa3ActivityDiagnosticCodes.LiteralKeyAmbiguous, MemberPath(path, property.Name),
                    "The value names the same member twice, or names a member in a letter case that fits more than one member of its type, so the conversion cannot tell which member is meant.",
                    "In the Elsa 3 workflow, write each member of the value once, spelled exactly as its type declares it, letter case included, and run the migration again. Example: {\"orderId\": 1, \"OrderId\": 2} names one member twice; keep one of the two.");
            if (matches.Length == 0) return (property.Name, property.Value.Clone());
            var member = matches[0];
            if (member.Name != property.Name)
                report(new(Elsa3ActivityDiagnosticCodes.LiteralKeyRewritten, MemberPath(path, property.Name),
                    $"Literal key '{property.Name}' was rewritten to the target JSON name '{member.Name}'.",
                    "Use the target's exact JSON member names in new workflows.", Elsa3MigrationDiagnosticSeverity.Info));
            var clrMember = member.AttributeProvider as MemberInfo;
            var memberSelection = clrMember?.GetCustomAttribute<JsonConversionAttribute>(true) is not null;
            if (member.CustomConverter is { } customConverter && !memberSelection && !JsonConversionContract.IsContractAdapter(customConverter))
            {
                report(CoverageUnavailable(MemberPath(path, member.Name), member.PropertyType, customConverter.GetType()));
                return (member.Name, property.Value.Clone());
            }
            var selected = context.ChildContract(member.PropertyType, contract, clrMember);
            return (member.Name, RewriteCore(property.Value, member.PropertyType, options, report, selected, MemberPath(path, member.Name), context));
        });
    }

    private static JsonElement RewriteObject(JsonElement value, Func<JsonProperty, (string Name, JsonElement Value)> convert)
    {
        using var stream = new MemoryStream();
        var changed = false;
        using (var writer = new Utf8JsonWriter(stream, new() { Encoder = JsonBaseline.Options.Encoder }))
        {
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject())
            {
                var mapped = convert(property);
                changed |= property.Name != mapped.Name || property.Value.GetRawText() != mapped.Value.GetRawText();
                writer.WritePropertyName(mapped.Name);
                writer.WriteRawValue(mapped.Value.GetRawText());
            }
            writer.WriteEndObject();
        }
        if (!changed) return value.Clone();
        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static JsonElement RewriteDate(JsonElement value, Type type, Elsa3ConversionOptions options, Action<Note> report, string path)
    {
        if (value.ValueKind != JsonValueKind.String) return value.Clone();
        var text = value.GetString()!;
        var separator = text.IndexOf('T');
        var hasOffset = separator >= 0 && (text.EndsWith('Z') || text.AsSpan(separator).IndexOfAny('+', '-') >= 0);
        if (hasOffset)
        {
            if (!value.TryGetDateTimeOffset(out _)) throw RefuseDate(path, "The value is written as a date and time with a time zone, but it is not a valid one. The form is '2026-03-01T09:00:00+01:00', or '2026-03-01T09:00:00Z' for UTC.");
            if (type != typeof(DateTimeOffset)) report(WallClock(path));
            return value.Clone();
        }
        if (options.DateInterpretation == Elsa3DateInterpretation.Refuse)
            throw RefuseDate(path, $"A date, or a date and time, is written without a time zone (such as '2026-03-01T09:00:00') for a {type.Name} value. Elsa 3 read it in its server's time zone, which the workflow does not record, so the conversion cannot tell which moment is meant.");
        if (!value.TryGetDateTime(out var local)) throw RefuseDate(path, "The value is not a valid date or date and time. The form is '2026-03-01' or '2026-03-01T09:00:00'.");
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        string interpreted;
        if (options.DateInterpretation == Elsa3DateInterpretation.SourceTimeZone)
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(options.SourceTimeZone!);
            if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local))
                throw RefuseDate(path, "The date and time falls in an hour that does not exist, or that comes twice, in the source time zone, because the clock changes for daylight saving there. The conversion cannot choose the moment: write the value with its offset to UTC at the end, such as +01:00.");
            try { interpreted = new DateTimeOffset(local, zone.GetUtcOffset(local)).ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", System.Globalization.CultureInfo.InvariantCulture); }
            catch (ArgumentException) { throw RefuseDate(path, "The date and time, read in the source time zone, falls outside the range of dates that can be stored."); }
        }
        else interpreted = local.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", System.Globalization.CultureInfo.InvariantCulture);
        report(new(Elsa3ActivityDiagnosticCodes.LiteralDateInterpreted, path,
            options.DateInterpretation == Elsa3DateInterpretation.SourceTimeZone
                ? "A date and time written without a time zone (such as '2026-03-01T09:00:00') was read in the source time zone set for this migration."
                : "A date and time written without a time zone (such as '2026-03-01T09:00:00') was read as UTC. Elsa 3 read it in its server's time zone, so the moment differs when that server was not on UTC: on a server in Amsterdam, 09:00 meant 08:00 UTC.",
            "No action is needed when the Elsa 3 server ran on UTC. Otherwise run the migration with the Elsa 3 server's time zone as the source time zone. Use the same setting every time this workflow is converted.",
            options.DateInterpretation == Elsa3DateInterpretation.SourceTimeZone ? Elsa3MigrationDiagnosticSeverity.Info : Elsa3MigrationDiagnosticSeverity.Warning));
        return JsonSerializer.SerializeToElement(interpreted, JsonBaseline.Options);
    }

    internal static Note WallClock(string path) => new(Elsa3ActivityDiagnosticCodes.LiteralDateWallClock, path,
        "Elsa 4 keeps a date and time as UTC. The moment stays the same, but the hour or the day read from it can differ from Elsa 3: 09:00 in Amsterdam is 08:00 UTC. An expression gives this value, so the conversion cannot see it.",
        "No action is needed when the workflow only compares the moment or passes it on. Check steps that show the time, or take the hour or the day from it: convert to the wanted time zone there.", Elsa3MigrationDiagnosticSeverity.Warning);

    private static LiteralRefusal RefuseDate(string path, string message) => new(Elsa3ActivityDiagnosticCodes.LiteralDateOffsetMissing, path, message,
        "For a value without a time zone: run the migration with the Elsa 3 server's time zone as the source time zone (date interpretation SourceTimeZone, with an IANA name such as 'Europe/Amsterdam'), or write the value in Elsa 3 with its time zone, as in '2026-03-01T09:00:00+01:00' or, for UTC, '2026-03-01T09:00:00Z'. Choose the date interpretation AssumeUtc only when reading such values as UTC is right. For a value that is not valid: correct it in the Elsa 3 workflow. Then run the migration again.");
    private static string MemberPath(string path, string name) => $"{path}[{JsonSerializer.Serialize(name, JsonBaseline.Options)}]";
    private sealed class LiteralConversionContext
    {
        private readonly Dictionary<JsonConversionContract, JsonSerializerOptions> options = new();
        private readonly Dictionary<(Type Type, MemberInfo? Member, JsonConversionContract Parent), JsonConversionContract> children = new();

        internal JsonSerializerOptions Options(JsonConversionContract contract)
        {
            if (!options.TryGetValue(contract, out var selected)) options.Add(contract, selected = contract.Options);
            return selected;
        }

        internal JsonConversionContract ChildContract(Type type, JsonConversionContract parent, MemberInfo? member = null)
        {
            var key = (type, member, parent);
            if (!children.TryGetValue(key, out var selected)) children.Add(key, selected = parent.ForNested(type, member));
            return selected;
        }
    }
    private static Note CoverageUnavailable(string path, Type type, Type converter) => new("json-unmatched-coverage-unavailable", path,
        $"Literal keys for {type.Name} are owned by converter {converter.FullName}; their shape was preserved without inferred rewrites.",
        "Check the literal against that converter's published JSON contract.", Elsa3MigrationDiagnosticSeverity.Info);

    internal sealed class LiteralRefusal(string code, string path, string message, string guidance) : Exception(message)
    {
        internal string Code { get; } = code;
        internal string Path { get; } = path;
        internal string Guidance { get; } = guidance;
    }
}
