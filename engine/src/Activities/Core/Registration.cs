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
    /// <summary>The syntax that the editor starts with. A connection input starts with <c>Connection</c>.</summary>
    public string? DefaultSyntax { get => field ?? (ConnectionType is null ? null : "Connection"); init; }

    /// <summary>The editor that Studio shows. Without one, a connection input gets the connection picker.</summary>
    public string? UIHint { get; init; }
    public IReadOnlyList<ActivityInputOptionDescriptor> Options { get; init; } = [];
    public string? OptionsProvider { get; init; }
    public IReadOnlyList<string> OptionsProviderDependencies { get; init; } = [];

    /// <summary>The keys of a map input that carry a credential. See <see cref="ActivityInputAttribute.CredentialKeys"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? CredentialKeys { get; init; }

    /// <summary>Whether this is a credential input that can't hold the text of a secret, so no workflow could ever set it.</summary>
    internal bool RefusesItsSecret => IsCredential &&
        (Type != "String" || CollectionKind is not (null or nameof(Primitives.Models.CollectionKind.Single)) || DefaultValue is not null || SecretBindingRefusal is not null);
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

    /// <summary>The key of the input that <see cref="BackgroundAttribute.TimeoutFaultInput"/> names.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TimeoutFaultInput { get; init; }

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

/// <summary>
/// An activity descriptor and the factory called in the current turn's service scope. The factory either creates the class
/// that the descriptor was read from, and the engine then sets its input properties, or it receives the input values.
/// </summary>
public sealed class ActivityRegistration
{
    private readonly Func<IServiceProvider, ActivityInputs?, IActivityImplementation> _create;
    private readonly IReadOnlyDictionary<string, PropertyInfo> _inputMembers = new Dictionary<string, PropertyInfo>();
    private readonly IReadOnlyDictionary<string, Type> _inputTypes = new Dictionary<string, Type>();
    internal Func<ActivityRuntimeCapabilities, string?>? CapabilityRefusal { get; init; }

    /// <summary>
    /// Creates a registration for an activity that only its descriptor describes, as an <see cref="IActivitySource"/> returns.
    /// Its inputs have built-in types or <c>Any</c>, and it has no children: both need a class.
    /// </summary>
    public ActivityRegistration(ActivityDescriptor descriptor, Func<IServiceProvider, ActivityInputs, IActivityImplementation> create,
        string? unavailable = null, string? keyPrefix = null)
    {
        if (descriptor.Kind == ActivityKind.Composite)
            throw new ArgumentException($"{descriptor.Type} has children, so it needs a class.", nameof(descriptor));
        (Descriptor, Unavailable, KeyPrefix) = (descriptor, unavailable, keyPrefix);
        _create = (services, inputs) => create(services, inputs ??
            throw new InvalidOperationException($"{descriptor.Type} has no class, so its factory needs the input values."));
        _inputTypes = ActivityInputs.TypesOf(descriptor);
    }

    /// <summary>Creates a class-backed registration and derives its runtime facts from its declared implementation.</summary>
    public ActivityRegistration(Type implementationType, ActivityDescriptor descriptor,
        Func<IServiceProvider, IActivityImplementation> create, string? unavailable = null, string? keyPrefix = null)
    {
        ArgumentNullException.ThrowIfNull(implementationType);
        if (!typeof(IActivityImplementation).IsAssignableFrom(implementationType))
            throw new ArgumentException("The implementation type must implement the activity contract.", nameof(implementationType));
        (Descriptor, Unavailable, KeyPrefix) = (descriptor, unavailable, keyPrefix);
        _create = (services, _) => create(services);
        ImplementationType = ProvidedBy = implementationType;
        _inputMembers = ActivityInputAttribute.InputsOf(implementationType)
            .Where(input => input.Property.SetMethod is { IsPublic: true })
            .ToDictionary(input => input.Key, input => input.Property, StringComparer.Ordinal);
        if (descriptor.Kind == ActivityKind.Composite &&
            implementationType.GetCustomAttribute<RepeatableCompositeInputsAttribute>(inherit: false) is { } retry)
            CompositeInputRetry = (retry.OnStart, retry.OnBodyCompleted);
    }

    public ActivityDescriptor Descriptor { get; }
    public string? Unavailable { get; }
    public string? KeyPrefix { get; }

    /// <summary>The module-declared callback boundaries for retrying unfinished input evaluation.</summary>
    public (bool OnStart, bool OnBodyCompleted) CompositeInputRetry { get; }

    /// <summary>The exact class the factory creates, or null when the factory receives the input values.</summary>
    public Type? ImplementationType { get; }

    /// <summary>The activity class, or the <see cref="IActivitySource"/> that returned the registration: its feature is the activity's.</summary>
    public Type? ProvidedBy { get; internal set; }

    /// <summary>The .NET types of the inputs, and of the result and the outputs that a class declares.</summary>
    public IReadOnlyCollection<Type> ValueTypes =>
        ImplementationType is { } activity ? ActivityClassDescriptor.ValueTypes(activity) : [.. _inputTypes.Values.Distinct()];

    /// <summary>Returns the .NET type that an input's value is read as, or null when the activity has no such input.</summary>
    public Type? FindInputType(string key) => FindInputMember(key)?.PropertyType ?? _inputTypes.GetValueOrDefault(key);

    /// <summary>Returns the declared writable member behind an ordinary class input key.</summary>
    public PropertyInfo? FindInputMember(string key) => _inputMembers.GetValueOrDefault(key);

    /// <summary>Returns the admission refusal for the capabilities selected for the run, if any.</summary>
    public string? UnavailableFor(ActivityRuntimeCapabilities capabilities) =>
        CapabilityRefusal is { } refusal ? refusal(capabilities) : Unavailable;

    public ActivityPreExecutionCheck? BeforeExecution { get; init; }
    public bool UsesInvocationIdentity { get; init; }

    /// <summary>The paths of the result's maps whose keys the activity writes in lower case.</summary>
    public IReadOnlyList<string> LowercaseResultMaps { get; init; } = [];

    /// <summary>The paths of the optional outputs whose absence leaves the variables they are stored in unchanged.</summary>
    public IReadOnlyList<string> PreservingResultPaths { get; init; } = [];

    /// <summary>Creates the activity for one call. An activity without a class needs its <paramref name="inputs"/>.</summary>
    public IActivityImplementation Create(IServiceProvider services, ActivityInputs? inputs = null)
    {
        var implementation = _create(services, inputs);
        if (ImplementationType is { } expected && implementation?.GetType() != expected)
            throw new InvalidOperationException($"The registration for '{Descriptor.Type}' did not create its declared implementation.");
        return implementation!;
    }
}

public interface IActivityRegistry
{
    IReadOnlyList<ActivityRegistration> All { get; }

    /// <summary>
    /// Returns the registration that runs an activity pinned at <paramref name="version"/>: the latest one with the same major version.
    /// It can be older than the pin, for example while the hosts of a cluster are upgraded one by one. Whether it has everything that a
    /// published workflow uses is checked when the workflow is loaded.
    /// </summary>
    ActivityRegistration? Find(string type, string version);
}

/// <summary>
/// Returns activities that data describes, such as the operations of an imported API, so they need no class each.
/// </summary>
/// <remarks>
/// A source reads what the host already has, never the network: a workflow must also load while a remote server is down. Its
/// activities stay the same while the host runs, and one whose contract changed needs a new version.
/// </remarks>
public interface IActivitySource
{
    /// <summary>
    /// Returns the registrations. Each <see cref="IActivityRegistry"/> calls this once, and every service scope has its own registry,
    /// so parse a file once and keep the result.
    /// </summary>
    IEnumerable<ActivityRegistration> Activities();
}
