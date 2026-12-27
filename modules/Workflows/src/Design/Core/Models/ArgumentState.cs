using System.Text.Json;
using Elsa.Expressions.Core.Models;

namespace Elsa.Workflows.Design.Core.Models;

public sealed record ArgumentState(
    string ReferenceKey,
    ArgumentValue Value,
    bool? AutoEvaluate,
    // Stable type aliases (the shared TypeAliasConvention), never an assembly-qualified name.
    string? EvaluatorType,
    string? StorageDriverType,
    bool? IsSensitive,
    AuthoredValueConversionRequest? Conversion = null
)
{
    public static ArgumentState Null(string refKey) => new(
        refKey,
        new ArgumentValue(null),
        null,
        null,
        null,
        null
    );

    /// <summary>
    /// True when the argument carries a value. A missing or null value, a JSON null or undefined element, an empty
    /// string, or a whitespace-only non-literal expression leaves the input unbound. The design-time required-input
    /// check and publication's handling of unbound inputs share this one definition.
    /// </summary>
    public bool IsBound() => Value?.Value switch
    {
        null => false,
        JsonElement { ValueKind: JsonValueKind.Undefined } => false,
        JsonElement { ValueKind: JsonValueKind.Null } => false,
        JsonElement { ValueKind: JsonValueKind.String } value => IsBoundString(Value.ExpressionType, value.GetString()),
        JsonElement { ValueKind: JsonValueKind.Object } value => IsBoundObject(value),
        _ => true
    };

    private static bool IsBoundString(string? expressionType, string? text) =>
        expressionType is null ||
        string.Equals(expressionType, "Literal", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(expressionType, "Object", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(expressionType, "Default", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(expressionType, CredentialInputBinding.SecretExpressionType, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(expressionType, "Connection", StringComparison.OrdinalIgnoreCase)
            ? !string.IsNullOrEmpty(text)
            : !string.IsNullOrWhiteSpace(text);

    private static bool IsBoundObject(JsonElement value) =>
        value.TryGetProperty("language", out _) &&
        value.TryGetProperty("capabilityProfile", out _) &&
        value.TryGetProperty("source", out var source) &&
        source.ValueKind == JsonValueKind.String
            ? !string.IsNullOrWhiteSpace(source.GetString())
            : true;
}
