using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.Tests.StoredData;

/// <summary>
/// The JSON that a type is stored as, one line for each member: its path, the kind of its value and, for an enum, every
/// value it can have. Nothing in it names a .NET type or property, so moving or renaming a class changes no line.
/// A member is required when reading fails without it.
/// </summary>
/// <remarks><c>JsonSchemaExporter</c> can't replace this: it fails on a record with a parameter such as <c>DateTimeOffset At = default</c>.</remarks>
internal sealed class JsonShape
{
    private static readonly Dictionary<Type, string> Kinds = new()
    {
        [typeof(string)] = "string", [typeof(char)] = "string", [typeof(Uri)] = "string", [typeof(Guid)] = "string (uuid)", [typeof(byte[])] = "string (base64)",
        [typeof(DateTime)] = "string (date and time)", [typeof(DateTimeOffset)] = "string (date and time)",
        [typeof(DateOnly)] = "string (date)", [typeof(TimeOnly)] = "string (time)", [typeof(TimeSpan)] = "string (duration)",
        [typeof(int)] = "integer", [typeof(long)] = "integer", [typeof(float)] = "number", [typeof(double)] = "number", [typeof(decimal)] = "number",
        [typeof(bool)] = "boolean",
        [typeof(object)] = "any", [typeof(JsonElement)] = "any", [typeof(JsonNode)] = "any", [typeof(JsonObject)] = "any object"
    };

    /// <summary>
    /// The converters of Elsa that write a value in the form it has without them. They keep text and JSON exact, or leave
    /// out a value that says nothing.
    /// </summary>
    private static readonly string[] FormKeepingConverters =
        ["LosslessUtf16StringConverter", "DurableKeyJson", "RawJsonElementConverter", "NullableJsonElementConverter", "ValueTypeDescriptorJsonConverter", "AuthoredMemberListJsonConverter`1"];

    private readonly JsonSerializerOptions _options;

    private JsonShape(JsonSerializerOptions options)
    {
        _options = new(options);
        foreach (var converter in options.Converters.Where(KeepsForm))
            _options.Converters.Remove(converter);
        _options.MakeReadOnly(populateMissingResolver: true);
    }

    public static IReadOnlyList<string> Lines(Type type, JsonSerializerOptions options) =>
        [.. new JsonShape(options).Read("$", type, null, ImmutableDictionary<Type, string>.Empty).Order(StringComparer.Ordinal)];

    public static IEnumerable<string> EnumNumbers(Type type) =>
        Enum.GetNames(type).Select(name => $"{Convert.ToInt64(Enum.Parse(type, name))} {name}");

    /// <param name="converter">The converter of the member itself, which goes before that of its type.</param>
    /// <param name="enclosing">The path of each type above this one, because a type can contain itself.</param>
    private IEnumerable<string> Read(string path, Type type, JsonConverter? converter, ImmutableDictionary<Type, string> enclosing)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (converter is not null && KeepsForm(converter))
            converter = null;
        if (type.IsEnum)
            return [$"{path}: {EnumValues(type, converter)}"];

        var info = _options.GetTypeInfo(type);
        converter ??= info.Converter;
        if (converter.GetType().Name == "Elsa3ConnectionJsonConverter")
            return [$"{path}: a connection as Elsa 3 writes it"];
        if (converter.GetType().Assembly != typeof(JsonSerializer).Assembly)
            throw new InvalidOperationException($"{path} is written by {converter.GetType()}. Say in {nameof(JsonShape)} what it writes.");
        if (Kinds.TryGetValue(type, out var kind))
            return [$"{path}: {kind}"];
        if (info.Kind == JsonTypeInfoKind.None)
            throw new InvalidOperationException($"{path} holds {type}. Say in {nameof(JsonShape)} which kind of value that is.");
        if (enclosing.TryGetValue(type, out var parent))
            return [$"{path}: the same as {parent}"];

        enclosing = enclosing.Add(type, path);
        return info.Kind switch
        {
            JsonTypeInfoKind.Enumerable => Read($"{path}[]", info.ElementType!, null, enclosing),
            JsonTypeInfoKind.Dictionary => Read($"{path}.*", info.ElementType!, null, enclosing),
            _ when info.PolymorphismOptions is { } variants => variants.DerivedTypes.SelectMany(variant =>
                Members($"{path}<{variants.TypeDiscriminatorPropertyName}={variant.TypeDiscriminator}>", _options.GetTypeInfo(variant.DerivedType), enclosing)),
            _ => Members(path, info, enclosing)
        };
    }

    private IEnumerable<string> Members(string path, JsonTypeInfo info, ImmutableDictionary<Type, string> enclosing)
    {
        var members = info.Properties.Where(property => property.Get is not null || property.Set is not null).ToArray();
        return members.Length == 0
            ? [$"{path}: no members"]
            : members.SelectMany(property =>
            {
                var member = $"{path}.{(property.IsExtensionData ? "*" : property.Name)}";
                var lines = Read(member, property.PropertyType, property.CustomConverter, enclosing);
                return property.IsRequired ? lines.Prepend($"{member}: required") : lines;
            });
    }

    private static bool KeepsForm(JsonConverter converter) => FormKeepingConverters.Contains(converter.GetType().Name);

    private string EnumValues(Type type, JsonConverter? converter)
    {
        var options = new JsonSerializerOptions(_options);
        if (converter is not null)
            options.Converters.Insert(0, converter);
        var stored = Enum.GetValues(type).Cast<object>().Select(value => JsonSerializer.SerializeToNode(value, type, options)!).ToArray();
        return stored.All(value => value.GetValueKind() == JsonValueKind.String)
            ? $"string {{{string.Join(", ", stored.Select(value => (string)value!).Distinct())}}}"
            : $"integer {{{string.Join(", ", EnumNumbers(type))}}}";
    }
}
