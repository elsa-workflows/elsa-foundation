using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Primitives.Models;

namespace Elsa.Activities;

public enum ActivityKind
{
    Leaf,
    Composite,
    Waiting
}

public sealed record ActivityInputDescriptor(
    string Key, string Type, bool Required, bool IsSensitive = false, bool IsCredential = false,
    bool WorkflowReference = false, string? ConnectionType = null)
{
    public bool IsNullable { get; init; }
    [JsonIgnore]
    public bool OmitNullLiteral { get; init; }
    public string? CollectionKind { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TypeReference? Element { get; init; }
    public SecretBindingRefusalReason? SecretBindingRefusal { get; init; }
    public string? DisplayName { get; init; }
    public string? Description { get; init; }
    public string? Category { get; init; }
    public float Order { get; init; }
    public InputTier? Tier { get; init; }
    public JsonElement? DefaultValue { get; init; }
    public string? DefaultSyntax { get; init; }
    public string? UIHint { get; init; }
    public IReadOnlyList<ActivityInputOptionDescriptor> Options { get; init; } = [];
    public string? OptionsProvider { get; init; }
    public IReadOnlyList<string> OptionsProviderDependencies { get; init; } = [];
}

public sealed record ActivityInputOptionDescriptor(string Label, JsonElement Value);

public sealed record ActivityOutputDescriptor(
    string Key, string Type, string? Path, bool IsRequired = true, ValueRepresentation? SourceRepresentation = null)
{
    public bool IsNullable { get; init; }
    public string? CollectionKind { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TypeReference? Element { get; init; }
    public string? DisplayName { get; init; }
    public string? Description { get; init; }
}

public sealed record ActivitySlotDescriptor(string Key, string Cardinality, string Property, string DisplayName)
{
    public string? CollectionProperty { get; init; }
    public string? ChildProperty { get; init; }
    public string? LabelProperty { get; init; }
    public string? SlotNameTemplate { get; init; }
    public string? ItemIdProperty { get; init; }
    public string? ConditionProperty { get; init; }
}

public sealed record ActivityStructureDescriptor(
    string Kind, string SchemaVersion, string Mode = "generic", bool SupportsScopedVariables = false);

public sealed record ActivityPresentation(string Name, string? Category = null, string? Description = null, string? Icon = null)
{
    public bool IsDiscoverable { get; init; } = true;
    public ActivityPaletteDescriptor? Palette { get; init; }
}

public sealed record ActivityPaletteDescriptor(
    IReadOnlyList<string> ContainerModes,
    IReadOnlyList<string> SlotIds,
    IReadOnlyList<string> AncestorActivityTypes,
    IReadOnlyList<string> ResourceKinds,
    string? Description = null);

public sealed record BackgroundPlacement(string? TimeoutInput, long DefaultTimeoutMilliseconds, string? TimeoutOutcome)
{
    internal const int DefaultFirstRetryDelayMilliseconds = 5_000;

    /// <inheritdoc cref="BackgroundAttribute.MaxAttempts"/>
    public int MaxAttempts { get; init; } = 1;

    /// <inheritdoc cref="BackgroundAttribute.FirstRetryDelayMilliseconds"/>
    public int FirstRetryDelayMilliseconds { get; init; } = DefaultFirstRetryDelayMilliseconds;
}

public sealed record ActivityValueOutcomeDescriptor(string InputKey, string? UnmatchedOutcome = null)
{
    /// <summary>Whether each successful completion selects a named outcome when the input configures outcomes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SelectsOnEveryCompletion { get; init; }
}

/// <summary>One outcome per case of a child slot, named after the case's label.</summary>
public sealed record ActivityCaseOutcomeDescriptor(string Slot, string? ModeProperty = null, string? EveryMatchMode = null);

public sealed record ActivityResultDescriptor(string Type, string? CollectionKind = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TypeReference? Element { get; init; }
}

/// <summary>The common description used by the toolbox, publication and execution.</summary>
public sealed record ActivityDescriptor(
    string Type,
    string Version,
    ActivityKind Kind,
    IReadOnlyList<ActivityInputDescriptor> Inputs,
    IReadOnlyList<ActivityOutputDescriptor> Outputs,
    IReadOnlyList<string> Outcomes,
    IReadOnlyList<ActivitySlotDescriptor> Slots,
    ActivityStructureDescriptor? Structure,
    bool IsTrigger,
    SideEffectProfile SideEffects,
    bool EffectFree,
    bool WaitsOnTimerOnly,
    BackgroundPlacement? Background,
    ActivityPresentation Presentation)
{
    public ActivityValueOutcomeDescriptor? ValueOutcomes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActivityCaseOutcomeDescriptor? CaseOutcomes { get; init; }

    /// <summary>The input holding a script body that selects outcomes and may use any visible variable and the workflow state.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScriptInput { get; init; }
    public ActivityResultDescriptor? Result { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AccessesWorkflowState { get; init; }

    /// <summary>The type names from another system that this activity replaces, for example Elsa 3 custom activities.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ReplacedTypes { get; init; }
}

/// <summary>An activity descriptor and the factory called in the current turn's service scope.</summary>
public sealed class ActivityRegistration(
    ActivityDescriptor descriptor,
    Func<IServiceProvider, IActivityImplementation> create,
    string? unavailable = null,
    string? keyPrefix = null)
{
    private readonly IReadOnlyDictionary<string, PropertyInfo>? _inputMembers;
    internal Func<ActivityRuntimeCapabilities, string?>? CapabilityRefusal { get; init; }

    /// <summary>Creates a class-backed registration and derives its runtime facts from its declared implementation.</summary>
    public ActivityRegistration(Type implementationType, ActivityDescriptor descriptor,
        Func<IServiceProvider, IActivityImplementation> create, string? unavailable = null, string? keyPrefix = null)
        : this(descriptor, create, unavailable, keyPrefix)
    {
        ArgumentNullException.ThrowIfNull(implementationType);
        if (!typeof(IActivityImplementation).IsAssignableFrom(implementationType))
            throw new ArgumentException("The implementation type must implement the activity contract.", nameof(implementationType));
        ImplementationType = implementationType;
        _inputMembers = ActivityClassDescriptor.DeclaredInputs(implementationType)
            .Where(input => input.Member.SetMethod is { IsPublic: true })
            .ToDictionary(input => input.Attribute.Key ?? input.Member.Name, input => input.Member, StringComparer.Ordinal);
        if (descriptor.Kind == ActivityKind.Composite &&
            implementationType.GetCustomAttribute<RepeatableCompositeInputsAttribute>(inherit: false) is { } retry)
            CompositeInputRetry = (retry.OnStart, retry.OnBodyCompleted);
    }

    /// <summary>The module-declared callback boundaries for retrying unfinished input evaluation.</summary>
    public (bool OnStart, bool OnBodyCompleted) CompositeInputRetry { get; }

    /// <summary>The exact class the factory creates, or null when the registration only has a descriptor and a factory.</summary>
    public Type? ImplementationType { get; }

    /// <summary>The CLR types of the inputs, the result and the outputs that the class declares.</summary>
    public IReadOnlyCollection<Type> ValueTypes =>
        ImplementationType is { } type ? ActivityClassDescriptor.ValueTypes(type) : [];

    /// <summary>Returns the declared writable member behind an ordinary class input key.</summary>
    public PropertyInfo? FindInputMember(string key) => _inputMembers?.GetValueOrDefault(key);

    public ActivityDescriptor Descriptor { get; } = descriptor;
    public string? Unavailable { get; } = unavailable;

    /// <summary>Returns the admission refusal for the capabilities selected for the run, if any.</summary>
    public string? UnavailableFor(ActivityRuntimeCapabilities capabilities) =>
        CapabilityRefusal is { } refusal ? refusal(capabilities) : Unavailable;

    public string? KeyPrefix { get; } = keyPrefix;
    public ActivityPreExecutionCheck? BeforeExecution { get; init; }
    public bool UsesInvocationIdentity { get; init; }

    /// <summary>The paths of the result's maps whose keys the activity writes in lower case.</summary>
    public IReadOnlyList<string> LowercaseResultMaps { get; init; } = [];

    /// <summary>The paths of the optional outputs whose absence leaves the variables they are stored in unchanged.</summary>
    public IReadOnlyList<string> PreservingResultPaths { get; init; } = [];

    public IActivityImplementation Create(IServiceProvider services)
    {
        var implementation = create(services);
        if (ImplementationType is { } expected && implementation?.GetType() != expected)
            throw new InvalidOperationException($"The registration for '{Descriptor.Type}' did not create its declared implementation.");
        return implementation!;
    }
}

public interface IActivityRegistry
{
    IReadOnlyList<ActivityRegistration> All { get; }
    ActivityRegistration? Find(string type, string version);
}

public interface IActivitySource
{
    IEnumerable<ActivityRegistration> Activities();
}

public interface IActivityWork
{
    string Name { get; }
    ValueTask<JsonElement?> RunAsync(ActivityWorkContext context, CancellationToken cancellationToken);
}

/// <summary>The committed input and stable identity of a background work attempt.</summary>
public sealed record ActivityWorkContext(
    JsonElement? Arguments, string RunId, string ActivityId, string? WaitId, string EffectKey, int Attempt);
