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

    private static readonly HashSet<string> NonExpressionSyntaxes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Literal",
        "Object",
        "Default",
        CredentialInputBinding.SecretExpressionType,
        "Connection",
        "Input",
        "Variable",
        "WorkflowRequest",
        "ActivityResult",
        "InputMember",
        "VariableMember",
        "WorkflowRequestMember",
        "ActivityResultMember"
    };

    /// <summary>
    /// True when the argument carries a value. A missing or null value, a JSON null or undefined element, an empty
    /// string, or a whitespace-only text expression (raw or portable) leaves the input unbound. Structured and literal
    /// bindings remain bound on whitespace strings and arbitrary JSON objects. The design-time required-input check and
    /// publication's handling of unbound inputs share this one definition. Text that can't be read, because the JSON
    /// escapes half a surrogate pair, is a value too.
    /// </summary>
    public bool IsBound()
    {
        try
        {
            return CarriesValue();
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private bool CarriesValue() => Value?.Value switch
    {
        null => false,
        JsonElement { ValueKind: JsonValueKind.Undefined } => false,
        JsonElement { ValueKind: JsonValueKind.Null } => false,
        JsonElement { ValueKind: JsonValueKind.String } value => IsBoundString(Value.ExpressionType, value.GetString()),
        JsonElement { ValueKind: JsonValueKind.Object } value => IsBoundObject(Value.ExpressionType, value),
        _ => true
    };

    private static bool IsTextExpressionType(string? expressionType) =>
        !string.IsNullOrWhiteSpace(expressionType) && !NonExpressionSyntaxes.Contains(expressionType);

    private static bool IsBoundString(string? expressionType, string? text) =>
        IsTextExpressionType(expressionType)
            ? !string.IsNullOrWhiteSpace(text)
            : !string.IsNullOrEmpty(text);

    private static bool IsBoundObject(string? expressionType, JsonElement value) =>
        !IsTextExpressionType(expressionType) ||
        !(value.TryGetProperty("language", out _) &&
          value.TryGetProperty("capabilityProfile", out _) &&
          value.TryGetProperty("source", out var source) &&
          source.ValueKind == JsonValueKind.String &&
          string.IsNullOrWhiteSpace(source.GetString()));
}
