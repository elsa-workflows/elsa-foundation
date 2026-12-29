using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>
/// Durable store for <see cref="WorkflowTriggerBinding"/> entries: the claims an activation holds on stimuli, such as a
/// route or an event. An activation's bindings are prepared with <see cref="PrepareActivationAsync"/> and become
/// visible when the slot switches to it (<see cref="ActivateAsync"/>), in the slot's commit.
/// </summary>
/// <remarks>
/// A binding names the published artifact that owns it, not a mutable authored definition: Elsa 4 pins the executable
/// a workflow runs.
/// </remarks>
public interface IWorkflowTriggerBindingStore
{
    /// <summary>Upserts a single trigger binding, keyed by its <see cref="WorkflowTriggerBinding.TriggerBindingId"/>.</summary>
    ValueTask<WorkflowTriggerBinding> SaveAsync(WorkflowTriggerBinding binding, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically replaces one activation's prepared bindings without exposing them to serving queries. An activation
    /// whose projection serves, or has served and is still stored, is refused until <see cref="DeleteByActivationAsync"/>
    /// removes it: reusing it would read as <see cref="WorkflowActivationProjectionState.Replaced"/> (#2193).
    /// </summary>
    ValueTask PrepareActivationAsync(
        string activationId,
        IReadOnlyCollection<WorkflowTriggerBinding> bindings,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromException(new NotSupportedException("This trigger-binding store does not support activation-scoped preparation."));

    /// <summary>
    /// Returns one finite, deterministically ordered page of prepared or active bindings owned by one
    /// activation. Callers whose business semantics require the complete activation projection must
    /// deliberately traverse the opaque continuation.
    /// </summary>
    ValueTask<WorkflowTriggerBindingPage> ListByActivationAsync(
        WorkflowTriggerBindingActivationPageQuery query,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromException<WorkflowTriggerBindingPage>(
            new NotSupportedException("This trigger-binding store does not support activation-scoped queries."));

    /// <summary>
    /// Makes one prepared activation visible and, when supplied, removes only the replaced activation from
    /// serving visibility. Rows are retained until activation-scoped cleanup.
    /// </summary>
    ValueTask ActivateAsync(
        string activationId,
        string? replacedActivationId,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromException(new NotSupportedException("This trigger-binding store does not support activation-scoped activation."));

    /// <summary>
    /// Reports where one activation's projection stands: missing, prepared but never served, serving, or switched off
    /// by the activation that replaced it. It must answer for an activation with no bindings. The activation
    /// coordinator reads it to check that the activation a slot names serves, which a slot and its projections switched
    /// in one commit always do (#2230).
    /// </summary>
    ValueTask<WorkflowActivationProjectionState> FindActivationStateAsync(
        string activationId,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes every binding owned by one activation without affecting shared artifacts or other slots.</summary>
    ValueTask DeleteByActivationAsync(string activationId, CancellationToken cancellationToken = default) =>
        ValueTask.FromException(new NotSupportedException("This trigger-binding store does not support activation-scoped deletion."));

    /// <summary>Removes every binding owned by the given artifact. Returns the number of bindings removed.</summary>
    ValueTask<int> DeleteByArtifactAsync(string artifactId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cross-artifact lookup used by the stimulus router: returns one finite page of active start-trigger
    /// bindings whose exact stimulus identity matches. Continue until the returned token is null when the
    /// operation requires every matching workflow.
    /// </summary>
    ValueTask<WorkflowTriggerBindingPage> ListByStimulusAsync(
        WorkflowTriggerBindingPageQuery query,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns one finite, deterministically ordered page of bindings owned by the given artifact.
    /// Callers rebuilding or replacing an entire artifact projection must deliberately traverse the
    /// opaque continuation.
    /// </summary>
    ValueTask<WorkflowTriggerBindingPage> ListByArtifactAsync(
        WorkflowTriggerBindingArtifactPageQuery query,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns one finite page of active bindings of the given stimulus type across all artifacts. Callers
    /// rebuilding a complete projection must traverse the opaque continuation deliberately.
    /// </summary>
    ValueTask<WorkflowTriggerBindingPage> ListByStimulusTypeAsync(
        WorkflowTriggerBindingTypePageQuery query,
        CancellationToken cancellationToken = default);
}
