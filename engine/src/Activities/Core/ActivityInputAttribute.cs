using System.Reflection;

namespace Elsa.Activities;

/// <summary>
/// Adds presentation metadata, a fixed key or the sensitivity of the value to an activity input. Every public property with
/// a public setter is an input, also without this attribute; <see cref="ActivityIgnoreAttribute"/> keeps one out. A composite
/// can declare an input on a property without a setter, and read it when it needs it with <see cref="CompositeContext.Input"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ActivityInputAttribute : Attribute
{
    /// <summary>The stable contract key. Defaults to the CLR property name when omitted.</summary>
    public string? Key { get; init; }

    /// <summary>A stored null literal leaves this input unset. An evaluated null still reaches the activity.</summary>
    public bool OmitNullLiteral { get; init; }

    /// <summary>
    /// The human-readable label shown for this input in the designer. When omitted, registration derives a
    /// humanized label from the CLR property name (e.g. <c>ExpectedStatusCodes</c> → <c>Expected Status Codes</c>).
    /// </summary>
    public string? DisplayName { get; init; }

    /// <summary>Optional help text shown alongside the input in the designer.</summary>
    public string? Description { get; init; }

    /// <summary>The input's relative presentation order within the activity property list.</summary>
    public float Order { get; init; }

    /// <summary>The optional category used to group the input in design-time property editors.</summary>
    public string? Category { get; init; }

    /// <summary>
    /// Optional literal default value, parsed by registration according to the input value type.
    /// </summary>
    public string? DefaultValue { get; init; }

    /// <summary>The expression syntax to use when the input has no authored value.</summary>
    public string? DefaultSyntax { get; init; }

    /// <summary>The design-time editor hint used to present this input.</summary>
    public string? UIHint { get; init; }

    /// <summary>Ordered string options. Each value is used as both label and authored value.</summary>
    public string[]? Options { get; init; }

    /// <summary>The case-sensitive key of a design-side dynamic options provider.</summary>
    public string? OptionsProvider { get; init; }

    /// <summary>Sibling inputs whose changes invalidate dynamically provided options.</summary>
    public string[]? OptionsProviderDependencies { get; init; }

    /// <summary>
    /// The input carries data that must not appear in logs, evidence or inspection output. Every binding of the input
    /// is compiled as sensitive, and an authored binding that marks it not sensitive is refused with <c>VF-ACT-005</c>.
    /// </summary>
    public bool IsSensitive { get; init; }

    /// <summary>
    /// The input carries a credential: it accepts only a secret reference or no binding. Implies
    /// <see cref="IsSensitive"/>, and every binding of the input requires encryption. Registration refuses
    /// the declaration on an input that could never be bound to a secret reference: one with a
    /// <see cref="DefaultValue"/>, one whose type is not <see cref="string"/>, or one the activity type names in
    /// <see cref="RefusesSecretBindingAttribute"/>.
    /// </summary>
    public bool IsCredential { get; init; }

    /// <summary>
    /// For an input that holds a map: the keys, in any case, that carry a credential, such as the Authorization header of an
    /// HTTP request. A workflow that sets one is refused before it is stored or published, because the value would be
    /// readable in its definition. Take the credential from an <see cref="ActivityConnectionAttribute"/> input instead.
    /// </summary>
    public string[]? CredentialKeys { get; init; }

    /// <summary>
    /// Optional designer disclosure tier. Presentation only: it is copied onto <c>InputDefinition.Tier</c> and the
    /// authoring catalog <c>tier</c> field. Leave unset for the client default.
    /// </summary>
    /// <remarks>
    /// Attribute parameters cannot be nullable enums, so the CLR default is <c>0</c> (not a defined
    /// <see cref="InputTier"/>). Reconciliation treats that default as unset and writes
    /// <see langword="null"/> to the catalog.
    /// </remarks>
    public InputTier Tier { get; init; }

    /// <summary>Publication pins the workflow chosen by this input for the activity to start.</summary>
    public bool WorkflowReference { get; init; }

    /// <summary>The inputs of an activity class with the property that holds each, in the order the class declares them.</summary>
    public static IReadOnlyList<(string Key, PropertyInfo Property)> InputsOf(Type activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        var inputs = ActivityClassDescriptor.VisibleProperties(activity)
            .Select(property => (Key: KeyOf(property)!, Property: property)).Where(input => input.Key is not null).ToArray();
        return inputs.GroupBy(input => input.Key, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } shared
            ? throw new InvalidOperationException($"Activity class '{activity.FullName}' has more than one input with key '{shared.Key}'.")
            : inputs;
    }

    private static string? KeyOf(PropertyInfo property)
    {
        if (property.IsDefined(typeof(ActivityIgnoreAttribute)))
            return null;
        if (property.GetCustomAttribute<ActivityInputAttribute>() is { } declared)
            return declared.Key ?? property.Name;
        return property.SetMethod is { IsPublic: true } ? property.Name : null;
    }
}
