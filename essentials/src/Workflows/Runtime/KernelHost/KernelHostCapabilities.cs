using Elsa.Activities.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>
/// What a kernel host's foundation runs. A workflow that needs a capability the host lacks is refused where it is mapped
/// (<see cref="NativeExecutableMapper.Map(Elsa.Workflows.Runtime.Core.Models.WorkflowExecutable, KernelHostCapabilities)"/>),
/// so publishing reports it as <c>definition_unsupported</c>, naming the node and what to change.
/// </summary>
/// <param name="Schedules">Managed recurrence for publication triggers.</param>
/// <param name="Timers">Timers, self-sends with a due time.</param>
/// <param name="Children">Child workflows, whether or not the parent waits.</param>
/// <param name="RequestWaits">The store supports resuming a workflow through a held request.</param>
/// <param name="SelfSends">
/// Self-sends, with which a turn that reaches the activity cap continues in the next. The host sets
/// <c>NativeExecutionOptions.SelfSends</c> from it: without them the Native model runs a burst on to its next wait, within its
/// bounds, past which the workflow faults (<c>native.burst.limit</c>).
/// </param>
public sealed record KernelHostCapabilities(bool Schedules = true, bool Timers = true, bool Children = true, bool SelfSends = true,
    bool RequestWaits = true) : IRuntimeActivityCapabilities
{
    /// <summary>A host whose foundation runs the complete built-in workflow capability set.</summary>
    public static KernelHostCapabilities All { get; } = new();

    /// <summary>Whether this shell serves authored request endpoints.</summary>
    public bool RequestEndpoints { get; init; } = true;

    /// <summary>The keys of this host's storage drivers. Elsa's own two are on every host, whether named here or not.</summary>
    public IReadOnlySet<string> StorageDrivers { get; init; } = new HashSet<string>();

    /// <summary>The part of these capabilities that decides which activities the host can run.</summary>
    internal Elsa.Activities.ActivityRuntimeCapabilities ForActivities => new(Schedules, Timers, Children, RequestEndpoints);

    /// <summary>The portable languages installed in this shell. Null permits reconstructing material without admission.</summary>
    internal Func<string, bool>? SupportsExpressionLanguage { get; init; }

    /// <summary>Why a recurrence is refused on a host without schedule actors.</summary>
    public const string SchedulesUnavailable =
        "This host does not support managed recurring starts. Remove the recurring trigger or use another workflow start.";
}
