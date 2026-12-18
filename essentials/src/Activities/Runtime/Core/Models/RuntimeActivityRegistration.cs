using System.Text.Json.Nodes;

namespace Elsa.Activities.Runtime.Core.Models;

/// <summary>Contributes a module-owned declaration while the activity still uses the legacy runtime contract.</summary>
public sealed record RuntimeActivityRegistration(Type ActivityType, Func<IServiceProvider, string?>? Unavailable = null,
    Func<IRuntimeActivityCapabilities, string?>? Availability = null, bool UseNativeTwin = false)
{
    public string? KeyPrefix { get; init; }
    public bool PublishStart { get; init; }
    /// <summary>A root node of this activity type is an independent entry for graph loop analysis.</summary>
    public bool IsIndependentGraphEntry { get; init; }
    public string? PersistedFrameType { get; init; }
    public bool ReadsVersionZeroWaitState { get; init; }
    /// <summary>Module-owned adaptations of literals written by older activity contracts.</summary>
    public IReadOnlyDictionary<string, RuntimeLiteralInputAdapter>? LegacyLiteralInputAdapters { get; init; }
    /// <summary>Reads the existing module-owned pin of an older compiled workflow-reference input.</summary>
    public IReadOnlyDictionary<string, string>? LegacyWorkflowReferenceMetadata { get; init; }
    /// <summary>Legacy result members whose absence leaves a capture unchanged.</summary>
    public IReadOnlyList<string>? PreserveAbsentCaptures { get; init; }
    /// <summary>Paths of result maps whose keys the registered activity emits in lowercase.</summary>
    public IReadOnlyList<string>? LowercaseResultMapKeys { get; init; }
}

/// <summary>Normalizes an existing literal to the activity's persisted input shape and supplies guidance when refused.</summary>
public sealed class RuntimeLiteralInputAdapter(Func<JsonNode?, JsonNode?> normalize, string refusal)
{
    public Func<JsonNode?, JsonNode?> Normalize { get; } = normalize;
    public string Refusal { get; } = refusal;
}

/// <summary>Capabilities that determine which legacy activities a composed runtime can run.</summary>
public interface IRuntimeActivityCapabilities
{
    bool Schedules { get; }
    bool Timers { get; }
    bool Children { get; }
    bool RequestEndpoints { get; }
    bool Decisions { get; }
}
