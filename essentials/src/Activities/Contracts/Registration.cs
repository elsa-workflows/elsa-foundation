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

public sealed record BackgroundPlacement(string? TimeoutInput, long DefaultTimeoutMilliseconds, string? TimeoutOutcome);

public sealed record ActivityValueOutcomeDescriptor(string InputKey, string? UnmatchedOutcome = null)
{
    /// <summary>Whether each successful completion selects a named outcome when the input configures outcomes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SelectsOnEveryCompletion { get; init; }
}

public sealed record ActivityResultDescriptor(string Type, string? CollectionKind = null);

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
    public ActivityResultDescriptor? Result { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AccessesWorkflowState { get; init; }
}

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class LegacyActivityCheckpointAttribute(
    string activityType, ActivityKind kind, string? keyPrefix, string frameType, bool readsVersionZeroState = false) : Attribute
{
    internal string ActivityType { get; } = activityType;
    internal ActivityKind Kind { get; } = kind;
    internal string? KeyPrefix { get; } = keyPrefix;
    internal string FrameType { get; } = frameType;
    internal bool ReadsVersionZeroState { get; } = readsVersionZeroState;
}

/// <summary>An activity descriptor and the factory called in the current turn's service scope.</summary>
public sealed class ActivityRegistration(
    ActivityDescriptor descriptor,
    Func<IServiceProvider, IActivityImplementation> create,
    string? unavailable = null,
    string? keyPrefix = null)
{
    private readonly IReadOnlyDictionary<string, PropertyInfo>? _inputMembers;
    private readonly Func<ActivityRuntimeCapabilities, string?>? _availability;

    /// <summary>Creates a class-backed registration and derives its runtime facts from its declared implementation.</summary>
    public ActivityRegistration(Type implementationType, ActivityDescriptor descriptor,
        Func<IServiceProvider, IActivityImplementation> create, string? unavailable = null, string? keyPrefix = null,
        bool hasOpaqueFactory = false, Type? invocationType = null)
        : this(descriptor, create, unavailable, keyPrefix)
    {
        ArgumentNullException.ThrowIfNull(implementationType);
        ImplementationType = implementationType;
        if (invocationType is not null &&
            (invocationType.IsAbstract || !typeof(IActivityImplementation).IsAssignableFrom(invocationType)))
            throw new ArgumentException("The invocation type must implement the activity contract.", nameof(invocationType));
        FactoryBindsDeclaredImplementation = invocationType is not null || !hasOpaqueFactory;
        BindingImplementationType = invocationType ??
            (FactoryBindsDeclaredImplementation && typeof(IActivityImplementation).IsAssignableFrom(implementationType) ? implementationType : null);
        // Keep the disclosed declaration's member policies visible when assessing an opaque factory.
        var inputType = BindingImplementationType ?? implementationType;
        if (typeof(IActivityImplementation).IsAssignableFrom(inputType))
        {
            _inputMembers = ActivityClassDescriptor.DeclaredInputs(inputType)
                .Where(input => input.Member.SetMethod is { IsPublic: true })
                .ToDictionary(input => input.Attribute.Key ?? input.Member.Name, input => input.Member, StringComparer.Ordinal);
        }
        if (FactoryBindsDeclaredImplementation && invocationType is null && descriptor.Kind == ActivityKind.Composite &&
            implementationType.GetCustomAttribute<RepeatableCompositeInputsAttribute>(inherit: false) is { } retry)
            CompositeInputRetry = (retry.OnStart, retry.OnBodyCompleted);
        if (!hasOpaqueFactory && invocationType is null &&
            implementationType.GetCustomAttribute<LegacyActivityCheckpointAttribute>(inherit: false) is { } checkpoint &&
            checkpoint.ActivityType == descriptor.Type && checkpoint.Kind == descriptor.Kind && checkpoint.KeyPrefix == keyPrefix &&
            (checkpoint.Kind == ActivityKind.Waiting && typeof(IStatefulActivity).IsAssignableFrom(implementationType) ||
             checkpoint.Kind == ActivityKind.Leaf && !checkpoint.ReadsVersionZeroState &&
             typeof(IActivity).IsAssignableFrom(implementationType) && !typeof(IStatefulActivity).IsAssignableFrom(implementationType) &&
             !typeof(CompositeActivity).IsAssignableFrom(implementationType)))
            LegacyWaitCheckpoint = (checkpoint.FrameType, checkpoint.ReadsVersionZeroState);
    }

    internal ActivityRegistration(Type implementationType, ActivityDescriptor descriptor,
        ActivityRuntimeCapabilities composition, Func<ActivityRuntimeCapabilities, string?> availability,
        Func<IServiceProvider, IActivityImplementation> create, string? keyPrefix = null)
        : this(implementationType, descriptor, create, keyPrefix: keyPrefix)
    {
        _availability = availability;
        Unavailable = availability(composition);
    }

    /// <summary>The historical frame name and optional waiting-state compatibility declared by the exact implementation.</summary>
    public (string? FrameType, bool ReadsVersionZeroState) LegacyWaitCheckpoint { get; }

    /// <summary>The module-declared callback boundaries for retrying unfinished input evaluation.</summary>
    public (bool OnStart, bool OnBodyCompleted) CompositeInputRetry { get; }

    /// <summary>The declared class used to derive this registration, when registration has a class declaration.</summary>
    public Type? ImplementationType { get; }

    /// <summary>The exact modern class whose declared inputs are hydrated at invocation, if known.</summary>
    public Type? BindingImplementationType { get; }

    /// <summary>Whether the registration identifies the exact class created by the factory.</summary>
    public bool FactoryBindsDeclaredImplementation { get; }

    /// <summary>Returns the declared writable member behind an ordinary class input key.</summary>
    public PropertyInfo? FindInputMember(string key) => _inputMembers?.GetValueOrDefault(key);

    public ActivityDescriptor Descriptor { get; } = descriptor;
    public string? Unavailable { get; } = unavailable;

    /// <summary>Returns the admission refusal for the capabilities selected for the run, if any.</summary>
    public string? UnavailableFor(ActivityRuntimeCapabilities capabilities) =>
        _availability is { } availability ? availability(capabilities) : Unavailable;

    public string? KeyPrefix { get; } = keyPrefix;
    public ActivityPreExecutionCheck? BeforeExecution { get; init; }
    public bool UsesInvocationIdentity { get; init; }

    /// <summary>Requests variable access when the published inline invocation declares a compatible access plan.</summary>
    public bool UsesInvocationVariables { get; init; }

    public IActivityImplementation Create(IServiceProvider services)
    {
        var implementation = create(services);
        if (BindingImplementationType is { } expected && implementation?.GetType() != expected)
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
