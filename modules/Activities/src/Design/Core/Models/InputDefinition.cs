using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;

namespace Elsa.Activities.Design.Core.Models;

/// <summary>
/// Design-time canvas description of an activity input. It repeats most of <see cref="OutputDefinition"/> instead of sharing a
/// base type, so that the input signature stays clear on its own.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="PropertyInfo"/> and <see cref="UISpecifications"/> are opaque, Studio-authored UI metadata
/// held as a verbatim <see cref="JsonElement"/> — never a CLR-typed <c>object</c> graph. Keeping them opaque
/// removes the last open-object-polymorphism dependency from the canonical StateSource.
/// </para>
/// <para>
/// <see cref="IsSensitive"/> and <see cref="IsCredential"/> carry the activity's sensitivity declaration
/// (<c>[ActivityInput(IsSensitive = true)]</c>, <c>[ActivityInput(IsCredential = true)]</c>). Each is <c>true</c> or
/// null, never <c>false</c>, and is left out of every serialized form while null, so an input that declares nothing
/// keeps the catalog content and hash it had before the flags existed.
/// </para>
/// <para>
/// <see cref="Tier"/> is the presentation-only disclosure group (<c>essential</c>, <c>optional</c>,
/// <c>setting</c>). It is left out of every serialized form while null. JSON catalogs and the descriptor/version API set
/// the same strings; CLR authors set <c>[ActivityInput(Tier = InputTier.Optional)]</c>.
/// </para>
/// </remarks>
public sealed record InputDefinition(
    string ReferenceKey,
    string Name,
    TypeReference Type,
    string? StorageDriverType,
    string DisplayName,
    string? Category,
    bool IsNullable,
    bool? IsBrowsable = null,
    bool? IsSerializable = null,
    string? Description = null,
    float Order = 0,
    string? UiHint = null,
    JsonElement? PropertyInfo = null,
    JsonElement? UISpecifications = null,
    bool IsRequired = false,
    JsonElement? DefaultValue = null,
    string? DefaultSyntax = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IsSensitive = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IsCredential = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tier = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ConnectionType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VariableAccess = null)
{
    private readonly JsonElement? _defaultValue = DefaultValue;

    /// <summary>A literal default; legacy JSON null without a syntax or with the Connection editor hint denotes no default.</summary>
    [JsonConverter(typeof(NullableJsonElementConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? DefaultValue
    {
        get => _defaultValue is { ValueKind: JsonValueKind.Null } &&
               (DefaultSyntax is null || (!string.IsNullOrWhiteSpace(ConnectionType) &&
                   string.Equals(DefaultSyntax, "Connection", StringComparison.OrdinalIgnoreCase)))
            ? null
            : _defaultValue;
        init => _defaultValue = value;
    }

    /// <summary>
    /// The keys of a map input that carry a credential (<c>[ActivityInput(CredentialKeys = [...])]</c>), such as the
    /// Authorization header of an HTTP request. A workflow definition that sets one is refused before it is stored.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? CredentialKeys { get; init; }

    /// <summary>Whether the input takes a secret: it is marked as sensitive or as a credential, or it is typed into a password box.</summary>
    public bool HidesValue() => IsSensitive == true || IsCredential == true || PasswordBox.IsHintedBy(UiHint);
}

/// <summary>
/// The direction of an input that binds a variable: the activity only reads it, or also writes it. Such an
/// input's <see cref="InputDefinition.Type"/> is the value type; its binding names a declared variable.
/// </summary>
public static class InputVariableAccess
{
    public const string Read = "Read";
    public const string ReadWrite = "ReadWrite";

    /// <summary>The authored expression type a variable-reference input accepts.</summary>
    public const string ExpressionType = "Variable";

    /// <summary>The editor hint the catalog gives a variable-reference input.</summary>
    public const string UiHint = "variable-picker";
}

/// <summary>
/// The design facet of a script activity (spec 1231 FR-026): it may read and write any visible variable by free name.
/// </summary>
public static class VariableAccessDesignFacet
{
    public const string Kind = "elsa.variable-access";
    public const string SchemaVersion = "1";
    public const string AccessesUndeclaredVariablesMember = "accessesUndeclaredVariables";

    /// <summary>Whether <paramref name="facets"/> mark the activity as accessing undeclared variables.</summary>
    public static bool AccessesUndeclaredVariables(IEnumerable<ActivityDesignFacet>? facets) =>
        facets?.Any(facet =>
            StringComparer.Ordinal.Equals(facet.Kind, Kind) &&
            facet.Payload.ValueKind == JsonValueKind.Object &&
            facet.Payload.TryGetProperty(AccessesUndeclaredVariablesMember, out var marked) &&
            marked.ValueKind == JsonValueKind.True) == true;
}

/// <summary>The independent workflow-state capability of an activity's authoring descriptor.</summary>
public static class WorkflowStateDesignFacet
{
    public const string Kind = "elsa.workflow-state";
    public const string SchemaVersion = "1";
    public static bool AccessesWorkflowState(IEnumerable<ActivityDesignFacet>? facets) =>
        facets?.Any(facet => facet.Kind == Kind) == true;
}
