using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>
/// Durable store for <see cref="WorkflowTriggerBinding"/> entries: the claims an activation holds on stimuli, such as a
/// route or an event. An activation's bindings are prepared with <see cref="PrepareActivationAsync"/> and become
/// active when the slot switches to it, in the slot's commit.
/// </summary>
/// <remarks>
/// A binding names the published artifact that owns it, not a mutable authored definition: Elsa 4 pins the executable
/// a workflow runs.
/// </remarks>
public interface IWorkflowTriggerBindingStore
{
    /// <summary>
    /// Stores one activation's bindings in one step, inactive until the slot switches to it. Preparing the same
    /// bindings again changes nothing. An activation whose projection serves, or has served and is still stored, is
    /// refused: reusing it would read as <see cref="WorkflowActivationProjectionState.Replaced"/> (#2193). The
    /// projection goes when the slot leaves its activation by a revert or a deactivation, or when the activation is
    /// discarded (<see cref="IWorkflowActivationSwitch.TryDiscardAsync"/>), which is refused while it serves.
    /// </summary>
    ValueTask PrepareActivationAsync(
        string activationId,
        IReadOnlyCollection<WorkflowTriggerBinding> bindings,
        CancellationToken cancellationToken = default);

    /// <summary>Returns the prepared or active bindings of one activation, ordered by their ids.</summary>
    ValueTask<IReadOnlyList<WorkflowTriggerBinding>> ListByActivationAsync(string activationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reports where one activation's projection stands: missing, prepared but never served, serving, or switched off
    /// by the activation that replaced it. It must answer for an activation with no bindings. The activation
    /// coordinator reads it to check that the activation a slot names serves, which a slot and its projections switched
    /// in one commit always do (#2230).
    /// </summary>
    ValueTask<WorkflowActivationProjectionState> FindActivationStateAsync(
        string activationId,
        CancellationToken cancellationToken = default);
}
