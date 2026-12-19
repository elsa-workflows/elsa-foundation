using Elsa.Activities.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>
/// What a kernel host's foundation runs. A workflow that needs a capability the host lacks is refused where it is mapped
/// (<see cref="NativeExecutableMapper.Map(Elsa.Workflows.Runtime.Core.Models.WorkflowExecutable, KernelHostCapabilities)"/>),
/// so publishing reports it as <c>definition_unsupported</c>, naming the node and what to change.
/// </summary>
/// <param name="Schedules">Managed recurrence for publication triggers.</param>
/// <param name="Timers">Timers, self-sends with a due time, which a Delay waits on.</param>
/// <param name="Children">Child workflows, which a Dispatch Workflow starts, waited or not.</param>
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

    /// <summary>Whether this shell serves authored HTTP endpoints.</summary>
    public bool RequestEndpoints { get; init; } = true;

    /// <summary>Why a recurrence is refused on a host without schedule actors.</summary>
    public const string SchedulesUnavailable =
        "This host does not support managed recurring starts. Remove the recurring trigger or use another workflow start.";

    /// <summary>Why a Delay is refused on a host without timers.</summary>
    public const string DelayUnavailable =
        "Delay doesn't run on this host yet. Remove it, or wait for an event or an HTTP request instead.";

    /// <summary>Why a Dispatch Workflow is refused on a host without child workflows.</summary>
    public const string DispatchUnavailable =
        "Dispatch Workflow doesn't run on this host yet. Remove it, or start the other workflow from an HTTP endpoint or an event.";

    /// <summary>The first node of <paramref name="workflow"/>, by id, that needs what this host lacks, with why; or null.</summary>
    internal (string Node, string Reason)? Refusal(Kernel.Native.Workflow workflow, Func<Kernel.Native.Node, string?>? checkFixture = null)
    {
        foreach (var node in workflow.Nodes.Values.OrderBy(node => node.Id, StringComparer.Ordinal))
        {
            if (checkFixture?.Invoke(node) is { } fixtureRefusal) return (node.Id, fixtureRefusal);
        }
        return null;
    }

}
