using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Primitives.Extensions;

namespace Elsa.Activities;

/// <summary>
/// Reads the values that an activity input offers, from one source: string options, typed options or an options provider.
/// An enum input without a source offers its members.
/// Refuses a declaration that no author could choose from, so the mistake shows when the activity is registered.
/// </summary>
internal static class ActivityInputOptions
{
    /// <summary>The largest integer that JavaScript, and so the designer, holds exactly.</summary>
    private const double MaxSafeInteger = 9007199254740991;

    // An enum input binds by member name, as an authored literal spells it.
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) } };

    public static IReadOnlyList<ActivityInputOptionDescriptor> Read(
        Type activity, PropertyInfo property, ActivityInputAttribute input, Func<IEnumerable<string>> inputKeys)
    {
        var typed = TypedOptions(property);
        var sources = (input.Options is null ? 0 : 1) + (typed.Length == 0 ? 0 : 1) + (input.OptionsProvider is null ? 0 : 1);
        if (sources > 1)
            throw Invalid("declares options from more than one source");
        if (string.Equals(input.UIHint, ActivityInputUIHints.ComboBox, StringComparison.OrdinalIgnoreCase))
        {
            if (!IsTextOrNumber(OptionType(property.PropertyType)))
                throw Invalid("uses a combo box, which takes any typed value, but is not a text or a number");
            if (input.IsSensitive || input.IsCredential)
                throw Invalid("uses a combo box, which shows its text, but is sensitive");
        }
        if (input.OptionsProvider is { } provider && string.IsNullOrWhiteSpace(provider))
            throw Invalid("declares a blank options provider");
        if (input.OptionsProviderDependencies is { Length: > 0 } dependencies)
        {
            if (input.OptionsProvider is null)
                throw Invalid("declares options provider dependencies without an options provider");
            if (dependencies.Except(inputKeys(), StringComparer.Ordinal).FirstOrDefault() is { } unknown)
                throw Invalid($"depends on '{unknown}', which is not an input of the activity");
        }

        var options = input.Options is { } texts ? texts.Select(text => Option(text, text)).ToArray()
            : typed.Length > 0 ? typed.Select(option => Option(option.Label, option.Value)).ToArray()
            : input.OptionsProvider is null ? EnumMembers(property) : [];
        if (options.GroupBy(option => option.Value.GetRawText()).FirstOrDefault(same => same.Count() > 1) is { } duplicate)
            throw Invalid($"offers the duplicate value {duplicate.Key}");
        return options;

        ActivityInputOptionDescriptor Option(string? label, object? value)
        {
            if (string.IsNullOrWhiteSpace(label) || value is null || value is string text && string.IsNullOrWhiteSpace(text))
                throw Invalid("offers a blank option");
            if (value is double.NaN or double.PositiveInfinity or double.NegativeInfinity or float.NaN or float.PositiveInfinity or float.NegativeInfinity)
                throw Invalid($"offers '{value}', which is not a finite number");

            try
            {
                var element = JsonSerializer.SerializeToElement(value, Json);
                RequireReadable(element, property);
                if (element.ValueKind == JsonValueKind.Number && element.GetDouble() is var number && Math.Truncate(number) == number && Math.Abs(number) > MaxSafeInteger)
                    throw Invalid($"offers {number:R}, which is outside JavaScript's safe integer range");
                return new(label, element);
            }
            catch (JsonException error)
            {
                throw Invalid($"offers '{value}', which is not compatible with '{OptionType(property.PropertyType).FullName}'", error);
            }
        }

        InvalidOperationException Invalid(string reason, Exception? inner = null) =>
            new($"Activity input '{activity.FullName}.{property.Name}' {reason}.", inner);
    }

    // A run reads the input through the property's own converter, so the converter decides which options are valid.
    private static void RequireReadable(JsonElement option, PropertyInfo property)
    {
        var input = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        var type = OptionType(input);
        if (property.GetCustomAttribute<JsonConverterAttribute>(inherit: true) is not { } declared)
        {
            option.Deserialize(type, Json);
            return;
        }

        var converter = declared.CreateConverter(input) ?? (JsonConverter)Activator.CreateInstance(declared.ConverterType!)!;
        var value = type == input ? option : JsonSerializer.SerializeToElement(new[] { option });
        value.Deserialize(input, new JsonSerializerOptions { Converters = { converter } });
    }

    // Options on an overriding property replace those of the property it overrides.
    private static ActivityInputOptionAttribute[] TypedOptions(PropertyInfo property) =>
        property.GetCustomAttributes<ActivityInputOptionAttribute>(inherit: false).ToArray() is { Length: > 0 } own
            ? own
            : property.GetCustomAttributes<ActivityInputOptionAttribute>(inherit: true).ToArray();

    // Spells each member as a run reads it: by its name in C#, unless the enum has its own converter.
    // Not for a combination of flags, which is no single member, or for a property's converter, which may read anything.
    private static ActivityInputOptionDescriptor[] EnumMembers(PropertyInfo property)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (!type.IsEnum || type.IsDefined(typeof(FlagsAttribute)) || property.IsDefined(typeof(JsonConverterAttribute), inherit: true))
            return [];

        var converts = type.IsDefined(typeof(JsonConverterAttribute));
        return [.. Enum.GetValues(type).Cast<Enum>().Distinct().Select(member => new ActivityInputOptionDescriptor(
            member.ToString().Humanize(), JsonSerializer.SerializeToElement<object>(converts ? member : member.ToString())))];
    }

    private static bool IsTextOrNumber(Type offered)
    {
        var type = Nullable.GetUnderlyingType(offered) ?? offered;
        return type == typeof(string) || !type.IsEnum && Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Decimal;
    }

    // A collection input offers its elements.
    private static Type OptionType(Type type) =>
        type == typeof(string) ? type
        : type.GetInterfaces().Append(type)
            .FirstOrDefault(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0] ?? type;
}
