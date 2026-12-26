using Elsa.Workflows.Runtime.Graph.Models;

namespace Elsa.Workflows.Runtime.Graph;

// The host (the Flowchart activity, a test harness) passes in what the engine reads and gets back what it decided: a
// pure step, (graph, state, one callback) -> (state, schedules, continuation). Nothing in this library knows an engine,
// a store or an activity.

/// <summary>The outcome names the engine itself reacts to.</summary>
public static class FlowchartOutcomes
{
    public const string Done = "Done";
    public const string Break = "Break";
}

/// <summary>One node of a graph, as the engine sees it: an id, and whether a run may start there (a trigger).</summary>
public sealed record FlowchartNode(string NodeId, bool IsTrigger = false);

/// <summary>
/// One call into the engine: who the container is, which trigger started the run, and what the engine asked the host
/// to schedule, in <see cref="Scheduled"/>.
/// </summary>
public sealed class FlowchartRun(string containerExecutionId, string? triggerNodeId = null)
{
    private readonly List<FlowchartScheduledNode> _scheduled = [];

    /// <summary>The container's own execution id: the producing id of last resort.</summary>
    public string ContainerExecutionId { get; } = containerExecutionId;

    /// <summary>The node whose trigger started the run, if any.</summary>
    public string? TriggerNodeId { get; } = triggerNodeId;

    /// <summary>What the engine asked the host to schedule in this call, in order.</summary>
    public IReadOnlyList<FlowchartScheduledNode> Scheduled => _scheduled;

    internal void ScheduleChildActivity(FlowchartScheduledNode node) => _scheduled.Add(node);
}

/// <summary>
/// A child the host must run. The host hands <see cref="ExecutionPathId"/> and <see cref="ExecutionScopeId"/> back in
/// the child's <see cref="FlowchartChildCompletion"/>.
/// </summary>
public sealed record FlowchartScheduledNode(
    string NodeId,
    string ExecutionPathId,
    string ExecutionScopeId,
    string? IterationKey,
    string SchedulingActivityExecutionId,
    string SchedulingCause);

/// <summary>A child completed.</summary>
/// <param name="OutcomeNames">The outcomes the child selected; none reads as Done, unless <paramref name="SelectsNone"/>.</param>
/// <param name="SelectsNone">
/// The child selected no outcome at all, explicitly (spec 1208 FR-004): no connection is followed, Done's included.
/// </param>
public sealed record FlowchartChildCompletion(
    string CompletedChildExecutableNodeId,
    string CompletedChildActivityExecutionId,
    IReadOnlyCollection<string> OutcomeNames,
    string? ExecutionPathId = null,
    string? ExecutionScopeId = null,
    bool SelectsNone = false);

public enum FlowchartStepKind
{
    /// <summary>The container keeps running: children are scheduled or paths wait.</summary>
    Defer,
    /// <summary>The container completes with <see cref="FlowchartStep.Outcome"/>.</summary>
    Complete,
    /// <summary>The container faults with <see cref="FlowchartStep.Fault"/>.</summary>
    Fault
}

public sealed record FlowchartFault(string Code, string Message);

/// <summary>
/// What one call decided. <see cref="State"/> is pruned for persistence (#382); the host passes exactly this state back
/// in at the next callback.
/// </summary>
public sealed record FlowchartStep(
    FlowchartStepKind Kind,
    FlowchartExecutionState State,
    IReadOnlyList<FlowchartScheduledNode> Scheduled,
    string? Outcome = null,
    FlowchartFault? Fault = null)
{
    /// <summary>
    /// The state as it is in memory at the end of the call, before pruning: what this call consumed, completed and
    /// cancelled is still in it. For a host's journal and checks; <see cref="State"/> is what is carried on.
    /// </summary>
    public FlowchartExecutionState Live { get; init; } = State;
}
