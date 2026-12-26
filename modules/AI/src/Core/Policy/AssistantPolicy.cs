using Elsa.AI.Core.Context;

namespace Elsa.AI.Core.Policy;

public sealed record AssistantPolicy(
    string Id,
    bool Enabled,
    bool ContextVisibility,
    AssistantContextSensitivity MaxContextSensitivity,
    IReadOnlyCollection<string> AllowedContextKinds,
    AssistantAutonomyMode AutonomyMode,
    AssistantAutonomyMode MaxAutonomyMode,
    IReadOnlyCollection<string> DeniedCapabilityIds,
    string RetentionLabel)
{
    public static AssistantPolicy Default { get; } = new(
        "default",
        Enabled: true,
        ContextVisibility: true,
        AssistantContextSensitivity.Sensitive,
        // Wildcards apply only after an installed module admits the context kind/schema.
        ["*"],
        // A new session opens on the safe "auto-apply low-risk" default, but the ceiling permits clients
        // to opt up to FullAuto ("Autopilot") — mutating tools run inline, risky edits still defer to review.
        AutonomyMode: AssistantAutonomyMode.AutoReadOnly,
        MaxAutonomyMode: AssistantAutonomyMode.FullAuto,
        DeniedCapabilityIds: [],
        RetentionLabel: "Configured by administrator");

    /// <summary>Whether a mutating tool must be routed through a proposal under the effective autonomy mode.</summary>
    public bool RequiresApprovalForMutations => AutonomyMode != AssistantAutonomyMode.FullAuto;

    /// <summary>The autonomy modes a client may request without exceeding <see cref="MaxAutonomyMode"/>, most restrictive first.</summary>
    public IReadOnlyCollection<AssistantAutonomyMode> AllowedAutonomyModes =>
        Enum.GetValues<AssistantAutonomyMode>().Where(mode => mode <= MaxAutonomyMode).ToList();

    /// <summary>Clamps a requested autonomy mode to this policy's <see cref="MaxAutonomyMode"/> ceiling.</summary>
    public AssistantAutonomyMode Clamp(AssistantAutonomyMode requested) => requested <= MaxAutonomyMode ? requested : MaxAutonomyMode;
}

/// <summary>
/// How much the assistant may do without per-mutation human approval. Ordered from most to least restrictive:
/// the integer value doubles as the autonomy "level" used when clamping a requested mode to a deployment ceiling.
/// </summary>
public enum AssistantAutonomyMode
{
    /// <summary>Every mutating tool becomes a reviewable proposal; read-only tools still run inline.</summary>
    Manual = 0,

    /// <summary>Read-only tools run inline; mutating tools become reviewable (and undoable) proposals.</summary>
    AutoReadOnly = 1,

    /// <summary>Mutating tools run inline without a proposal step.</summary>
    FullAuto = 2
}
