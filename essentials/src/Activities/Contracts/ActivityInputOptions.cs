using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Activities;

/// <summary>
/// Reads the values that an activity input offers, from one source: string options, typed options or an options provider.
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
            : typed.Select(option => Option(option.Label, option.Value)).ToArray();
        if (options.GroupBy(option => option.Value.GetRawText()).FirstOrDefault(same => same.Count() > 1) is { } duplicate)
            throw Invalid($"offers the duplicate value {duplicate.Key}");
        return options;

        ActivityInputOptionDescriptor Option(string? label, object? value)
        {
            if (string.IsNullOrWhiteSpace(label) || value is null || value is string text && string.IsNullOrWhiteSpace(text))
                throw Invalid("offers a blank option");
            if (value is double.NaN or double.PositiveInfinity or double.NegativeInfinity or float.NaN or float.PositiveInfinity or float.NegativeInfinity)
                throw Invalid($"offers '{value}', which is not a finite number");

            var type = OptionType(property.PropertyType);
            try
            {
                var element = JsonSerializer.SerializeToElement(value, Json);
                element.Deserialize(type, Json);
                if (element.ValueKind == JsonValueKind.Number && element.GetDouble() is var number && Math.Truncate(number) == number && Math.Abs(number) > MaxSafeInteger)
                    throw Invalid($"offers {number:R}, which is outside JavaScript's safe integer range");
                return new(label, element);
            }
            catch (JsonException error)
            {
                throw Invalid($"offers '{value}', which is not compatible with '{type.FullName}'", error);
            }
        }

        InvalidOperationException Invalid(string reason, Exception? inner = null) =>
            new($"Activity input '{activity.FullName}.{property.Name}' {reason}.", inner);
    }

    // Options on an overriding property replace those of the property it overrides.
    private static ActivityInputOptionAttribute[] TypedOptions(PropertyInfo property) =>
        property.GetCustomAttributes<ActivityInputOptionAttribute>(inherit: false).ToArray() is { Length: > 0 } own
            ? own
            : property.GetCustomAttributes<ActivityInputOptionAttribute>(inherit: true).ToArray();

    // A collection input offers its elements.
    private static Type OptionType(Type type) =>
        type == typeof(string) ? type
        : type.GetInterfaces().Append(type)
            .FirstOrDefault(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0] ?? type;
}
