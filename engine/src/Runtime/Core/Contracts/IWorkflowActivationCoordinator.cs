using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>
/// Runtime-owned entry point for the complete activation and deactivation lifecycle.
/// </summary>
/// <remarks>
/// Every call moves its slot through one commit of <see cref="IWorkflowActivationSwitch"/>, whose documentation describes
/// what a refusal, a failure, a cancellation or a stopped process leaves behind. A database that is away for a moment is not
/// a result: the call undoes what it can and throws the database's exception, and the caller can ask again.
/// </remarks>
public interface IWorkflowActivationCoordinator
{
    ValueTask<WorkflowActivationResult> ActivateAsync(
        WorkflowActivationCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<WorkflowActivationResult> DeactivateAsync(
        WorkflowDeactivationCommand command,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Activates exact stored native/model material through the same slot and serving-projection switch.
    /// The definition can differ from the one the material names, because workflows with the same content share one stored
    /// executable. A coordinator that serves native workflows only refuses model material.
    /// </summary>
    ValueTask<WorkflowActivationResult> ActivateMaterialAsync(
        WorkflowMaterialActivationCommand command,
        CancellationToken cancellationToken = default);

    /// <summary>Retracts a logical definition's native/model slot through the ordinary protected transition.</summary>
    ValueTask<WorkflowActivationResult> DeactivateMaterialAsync(
        WorkflowMaterialDeactivationCommand command,
        CancellationToken cancellationToken = default);

    /// <summary>Whether an empty slot can still await acknowledgment of its external serving projection.</summary>
    bool RequiresInactiveAcknowledgment => false;

    /// <summary>
    /// Makes sure the activation the slot names serves, and writes nothing when it does. A slot a version before #2230 left
    /// on its way to serving is repaired (<see cref="IWorkflowActivationSwitch.TryRepairAsync"/>) and the trigger
    /// observers are told, as of an activation, without failing on them. Any other slot whose activation does not serve is
    /// reported as failed, naming how to clear it, so nothing builds on it. <see cref="ActivateAsync"/> does the same first.
    /// </summary>
    /// <returns>
    /// <see cref="WorkflowActivationOutcome.AlreadyActive"/> when the slot's activation serves, repaired or not;
    /// <see cref="WorkflowActivationOutcome.AlreadyInactive"/> for an empty slot; and
    /// <see cref="WorkflowActivationOutcome.Failed"/> at <see cref="WorkflowActivationStep.ProjectionActivation"/> for a
    /// slot whose activation does not serve and cannot be repaired.
    /// </returns>
    ValueTask<WorkflowActivationResult> EnsureServingAsync(
        string workflowDefinitionId,
        string slotName,
        CancellationToken cancellationToken = default);
}
