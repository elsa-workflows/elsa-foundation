using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Publishing.Testing;

/// <summary>
/// Stands in for a host's activation coordinator where a test follows what Publishing does with its answers. It answers
/// from the slot when the slot already serves the same version of the artifact, and otherwise stores the candidate's
/// source reference and moves the slot through the runtime's activation switch. It maps, indexes and serves nothing, so
/// it accepts any executable; <see cref="FailAt"/> makes it answer as a host that cannot activate.
/// <para>
/// A deactivation whose switch fails is its answer, not an exception, unless the database is away for a moment; an
/// activation's goes on to the caller. An empty slot is not modelled, because Publishing never asks to deactivate one.
/// </para>
/// <para>
/// Given the binding store the switch writes to, which <see cref="Register"/> and <see cref="From"/> always pass, an
/// occupied slot serves only when that switch has switched its activation on. Built without one, every occupied slot
/// serves, so such a test can seed a slot through the authority alone.
/// </para>
/// </summary>
internal sealed class SlotActivationCoordinator(
    IWorkflowActivationAuthority authority,
    IWorkflowActivationSwitch activationSwitch,
    IWorkflowExecutableSourceReferenceStore references,
    TimeProvider clock,
    IWorkflowTriggerBindingStore? bindings = null) : IWorkflowActivationCoordinator
{
    private (WorkflowActivationStep Step, string Diagnostic)? _failure;

    /// <summary>Makes this stand-in the coordinator of a composed host.</summary>
    public static void Register(IServiceCollection services) => services.AddScoped<IWorkflowActivationCoordinator>(From);

    /// <summary>Builds the stand-in over the slot authority, switch and reference store that <paramref name="host"/> registers.</summary>
    public static SlotActivationCoordinator From(IServiceProvider host) => new(
        host.GetRequiredService<IWorkflowActivationAuthority>(),
        host.GetRequiredService<IWorkflowActivationSwitch>(),
        host.GetRequiredService<IWorkflowExecutableSourceReferenceStore>(),
        host.GetRequiredService<TimeProvider>(),
        host.GetRequiredService<IWorkflowTriggerBindingStore>());

    /// <summary>Answers every activation as failed at <paramref name="step"/>, as a host does that cannot map, serve or prepare the workflow.</summary>
    public SlotActivationCoordinator FailAt(WorkflowActivationStep step, string diagnostic)
    {
        _failure = (step, diagnostic);
        return this;
    }

    public async ValueTask<WorkflowActivationResult> EnsureServingAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken = default)
    {
        var slot = await SlotAsync(workflowDefinitionId, slotName, cancellationToken);
        if (slot.ActiveActivationId is not { } activationId)
            return new(true, WorkflowActivationOutcome.AlreadyInactive, slot);
        if (bindings is not null && await bindings.FindActivationStateAsync(activationId, cancellationToken) != WorkflowActivationProjectionState.Active)
            return new(false, WorkflowActivationOutcome.Failed, slot, Diagnostic: $"Activation '{activationId}' is not switched on.",
                FailedStep: WorkflowActivationStep.ProjectionActivation);
        return new(true, WorkflowActivationOutcome.AlreadyActive, slot);
    }

    public async ValueTask<WorkflowActivationResult> ActivateAsync(WorkflowActivationCommand command, CancellationToken cancellationToken = default)
    {
        var identity = command.Executable.Identity;
        var slot = await SlotAsync(identity.DefinitionId, command.SlotName, cancellationToken);
        if (_failure is { } failure)
            return new(false, WorkflowActivationOutcome.Failed, slot, Diagnostic: failure.Diagnostic, FailedStep: failure.Step);
        // A takeover from another owner moves the slot even when it serves the same version.
        var takesOver = command.OwnershipIntent == WorkflowActivationOwnershipIntent.TakeOver && slot.Source is { } incumbent &&
            !incumbent.IsSameOwnerAs(command.Source);
        if (!takesOver && await ServedReferenceAsync(slot, cancellationToken) is { } served && served.ArtifactId == identity.ArtifactId &&
            served.TenantId == command.Reference.TenantId && WorkflowExecutableSourceReferenceComparer.SameVersionAndSidecars(served, command.Reference))
            return new(true, WorkflowActivationOutcome.AlreadyActive, slot, served);

        var now = clock.GetUtcNow();
        var activationId = command.ActivationId;
        var reference = command.Reference with
        {
            SourceReferenceId = WorkflowActivationReferenceIdentity.Create(activationId),
            ActivationId = activationId,
            SlotId = slot.SlotId
        };
        // A reference is stored retired and goes live with the switch.
        await references.SaveAsync(reference.Retire(now, WorkflowActivationSwitchRules.NotServingRetireReason), cancellationToken);
        // The switch moves a slot only to an activation whose rows are prepared, also when it has none.
        if (bindings is not null)
            await bindings.PrepareActivationAsync(activationId, [], cancellationToken);

        var transition = await activationSwitch.TryActivateAsync(
            new(identity.DefinitionId, command.SlotName, activationId, command.Source, command.ExpectedRevision, now, command.OwnershipIntent), cancellationToken);
        if (transition.Succeeded)
            return new(true, WorkflowActivationOutcome.Activated, transition.Slot, reference, transition.ReplacedActivationId);

        await activationSwitch.TryDiscardAsync(activationId, CancellationToken.None);
        return new(false, WorkflowActivationOutcome.Conflict, transition.Slot, Conflict: transition.Conflict, Diagnostic: transition.Diagnostic);
    }

    public async ValueTask<WorkflowActivationResult> DeactivateAsync(WorkflowDeactivationCommand command, CancellationToken cancellationToken = default)
    {
        var definitionId = command.Executable.Identity.DefinitionId;
        var slot = await SlotAsync(definitionId, command.SlotName, cancellationToken);
        WorkflowActivationTransition transition;
        try
        {
            transition = await activationSwitch.TryDeactivateAsync(
                new(definitionId, command.SlotName, command.Source, command.ExpectedRevision, clock.GetUtcNow()), cancellationToken);
        }
        // A cancelled call and a database that is away for a moment say nothing about the slot: they go on to the caller.
        catch (Exception exception) when (exception is not OperationCanceledException && !DatabaseFailures.IsTemporary(exception))
        {
            return new(false, WorkflowActivationOutcome.Failed, slot, Diagnostic: exception.Message, FailedStep: WorkflowActivationStep.SlotTransition);
        }
        return transition.Succeeded
            ? new(true, WorkflowActivationOutcome.Deactivated, transition.Slot, ReplacedActivationId: transition.ReplacedActivationId)
            : new(false, WorkflowActivationOutcome.Conflict, transition.Slot, Conflict: transition.Conflict, Diagnostic: transition.Diagnostic);
    }

    // No test on this stand-in publishes model material or one executable under two definitions, which is all Publishing sends here.
    public ValueTask<WorkflowActivationResult> ActivateMaterialAsync(WorkflowMaterialActivationCommand command, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The stand-in activates executables only.");

    public ValueTask<WorkflowActivationResult> DeactivateMaterialAsync(WorkflowMaterialDeactivationCommand command, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The stand-in deactivates executables only.");

    private async ValueTask<WorkflowExecutableSourceReference?> ServedReferenceAsync(WorkflowActivationSlot slot, CancellationToken cancellationToken) =>
        slot.ActiveActivationId is { } activationId &&
        await references.FindAsync(WorkflowActivationReferenceIdentity.Create(activationId), cancellationToken) is { DeletedAt: null } live
            ? live
            : null;

    private async ValueTask<WorkflowActivationSlot> SlotAsync(string definitionId, string slotName, CancellationToken cancellationToken) =>
        await authority.FindAsync(definitionId, slotName, cancellationToken) ??
        new(WorkflowActivationSlotIdentity.Create(definitionId, slotName), definitionId, slotName, null, null, 0, clock.GetUtcNow());
}
