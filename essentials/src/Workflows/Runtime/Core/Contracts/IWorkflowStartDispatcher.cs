using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>
/// Dispatches workflow execution starts through the workflow execution agent boundary.
/// </summary>
public interface IWorkflowStartDispatcher
{
    /// <summary>Explicitly qualify native child source preservation through awaited actor activation; legacy transports refuse.</summary>
    bool CanDispatchChildHistorySource(IRuntimeHistoryObservationWriter writer, IRuntimeHistoryStore reader) => false;

    /// <summary>Qualifies saved-source causal transport against the selected history pair; does not invent a target receipt.</summary>
    /// <exception cref="Elsa.Workflows.Runtime.Core.Exceptions.RuntimePostCommitSourceBoundaryException">Selected provider qualification failed; preserves kind, cause and unavailable classification.</exception>
    bool CanPreserveHistoryCausation(string intentKind, IRuntimeHistoryObservationWriter writer, IRuntimeHistoryStore reader) => false;

    /// <summary>Qualify the actual source/material/execution services for saved stimulus starts; legacy dispatchers refuse.</summary>
    bool CanDispatchSavedStimulus(IStimulusDeliveryStore sources, IWorkflowExecutableStore material,
        IWorkflowExecutionStateStore executions) => false;

    /// <summary>
    /// Dispatches a start of the stored artifact. Ordinary new starts are gated on Source References and refused
    /// with a <see cref="Elsa.Workflows.Runtime.Core.Exceptions.WorkflowExecutableReferenceRejectedException"/> when the
    /// artifact has no single authoritative live reference of <paramref name="requiredScope"/> (published dispatch
    /// requires a live Published reference; a test-run dispatch requires a live TestRun reference and its ExpiresAt is
    /// enforced). Public callers set <see cref="WorkflowExecutionStartDispatchRequest.ProvenanceRequirement"/> to
    /// <see cref="WorkflowExecutableProvenanceRequirement.RequireLiveReference"/> and fail closed. The request's
    /// explicit legacy-compatibility default exists only for internal seeded/direct artifacts that predate source
    /// references; those executions pin immutable content identity and null source provenance.
    /// Internal retained-dependency starts use their exact committed edge. Internal stimulus-delivery starts instead
    /// require an exact physically verified cohort and its retention-acceptance witness before even duplicate lookup;
    /// their captured publication may be retired. Ordinary policy, root scope, keys and shedding still apply.
    /// Saved duplicates must match the complete cohort pin and root scope, preserving their actual winning source.
    /// </summary>
    /// <param name="dispatchOptions">
    /// Optional per-request dispatch options forwarded verbatim to the workflow execution agent.
    /// It carries the ambient request scope the in-process inline drain uses to build activity execution contexts.
    /// <c>null</c> ⇒ <see cref="WorkflowExecutionCommandDispatchOptions.Default"/> (identical to the pre-089 single-arg behavior).
    /// </param>
    /// <exception cref="Elsa.Workflows.Runtime.Core.Exceptions.WorkflowExecutableStartRejectedException">Start policy, saved authority/entry/context/wire fidelity, or the executable's input contract (category <see cref="Elsa.Workflows.Runtime.Core.Exceptions.WorkflowExecutableStartRejectionCategory.Input"/>) refuses the request before enqueue. A new start enqueues its inputs with declared defaults applied.</exception>
    /// <exception cref="Elsa.Workflows.Runtime.Core.Exceptions.StimulusDeliveryBoundaryException">The saved source provider cannot validate its physical source, cohort or publisher. Its source ID and cause are preserved; unavailable dependencies are distinguished.</exception>
    /// <exception cref="Elsa.Workflows.Runtime.Core.Exceptions.RuntimePostCommitOutboxStaleClaimException">The saved source's current owner/fence/deadline no longer admits this delivery.</exception>
    /// <exception cref="Elsa.Workflows.Runtime.Core.Exceptions.WorkflowExecutableSourceReadException">Ordinary live-reference selection cannot read authoritative references; artifact/scope and cause are preserved.</exception>
    /// <exception cref="Elsa.Workflows.Runtime.Core.Exceptions.WorkflowExecutableNotFoundException">A new start's pinned executable material is unavailable.</exception>
    /// <exception cref="OperationCanceledException">Requested cancellation propagates.</exception>
    ValueTask<WorkflowExecutionStartDispatchResult> DispatchAsync(
        WorkflowExecutionStartDispatchRequest request,
        WorkflowExecutableReferenceScope requiredScope = WorkflowExecutableReferenceScope.Published,
        WorkflowExecutionCommandDispatchOptions? dispatchOptions = null,
        CancellationToken cancellationToken = default);
}

/// <summary>A host's dispatcher for direct authoring Test Runs in an exact runtime test scope.</summary>
public interface IWorkflowDirectTestRunDispatcher : IWorkflowStartDispatcher
{
    /// <summary>Keyed trigger discovery for private Test Runs. The ordinary publication extractor stays separate.</summary>
    const string TriggerBindingKey = "workflow-test-run";

    /// <summary>Whether this host can admit the exact scoped trigger driver.</summary>
    bool SupportsTrigger(string driverId);

    /// <summary>Observes the isolated root selected by durable Test Run scope and source evidence.</summary>
    /// <returns>The observed state, or null when the scope, source or actor do not agree.</returns>
    ValueTask<WorkflowDirectTestRunObservation?> ObserveAsync(WorkflowTestScopeRecord scope, WorkflowExecutableSourceReference source,
        CancellationToken cancellationToken = default);

    /// <summary>Confirms physical retirement of the exact committed root bound to this scope.</summary>
    ValueTask<bool> WasCommittedRootRetiredAsync(WorkflowTestScopeRecord scope, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(false);

    /// <summary>Requests cancellation of the exact isolated actor after its authoring scope closes.</summary>
    ValueTask RequestStopAsync(WorkflowTestScope scope, string workflowExecutionId, CancellationToken cancellationToken = default);

    /// <summary>Observes whether the exact isolated test actor is terminal.</summary>
    ValueTask<bool> IsStoppedAsync(WorkflowTestScope scope, string workflowExecutionId, CancellationToken cancellationToken = default);
}

/// <summary>The durable evidence for a scoped Test Run's isolated root.</summary>
public enum WorkflowDirectTestRunObservation
{
    Prepared,
    Pending,
    Disarmed,
    Started,
    Ended,
    Retired,
    CompletedWithoutRecord,
    Unavailable,
    Refused,
    RateLimited
}
