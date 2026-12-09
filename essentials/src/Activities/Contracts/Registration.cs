using System.Text.Json;

namespace Elsa.Activities;

public enum ActivityKind
{
    Leaf,
    Composite,
    Waiting
}

public sealed record ActivityInputDescriptor(
    string Key, string Type, bool Required, bool IsSensitive = false, bool IsCredential = false, bool WorkflowReference = false);

public sealed record ActivityOutputDescriptor(string Key, string Type, string? Path);

public sealed record ActivitySlotDescriptor(string Key, string Cardinality);

public sealed record ActivityStructureDescriptor(string Kind, int SchemaVersion);

public sealed record ActivityPresentation(string Name, string? Category = null, string? Description = null, string? Icon = null);

public sealed record BackgroundPlacement(string? TimeoutInput, long DefaultTimeoutMilliseconds, string? TimeoutOutcome);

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
    ActivityPresentation Presentation);

/// <summary>An activity descriptor and the factory called in the current turn's service scope.</summary>
public sealed class ActivityRegistration(
    ActivityDescriptor descriptor,
    Func<IServiceProvider, IActivity> create,
    string? unavailable = null,
    string? keyPrefix = null)
{
    public ActivityDescriptor Descriptor { get; } = descriptor;
    public string? Unavailable { get; } = unavailable;
    public string? KeyPrefix { get; } = keyPrefix;

    public IActivity Create(IServiceProvider services) => create(services);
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
