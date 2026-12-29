using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Publishing.Testing;

/// <summary>
/// Stands in for a host's activation coordinator where a test follows what Publishing does with its answers. It answers
/// from the slot when the slot already serves the same version of the artifact, and otherwise stores the candidate's
/// source reference and moves the slot through the runtime's activation switch. A deactivation whose switch fails is its
/// answer, not an exception, unless the database is away for a moment. It maps, indexes and serves nothing, so it accepts any
/// executable and treats every occupied slot as serving; <see cref="FailAt"/> makes it answer as a host that cannot
/// activate.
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

    public ValueTask<WorkflowActivationResult> ActivateAsync(WorkflowActivationCommand command, CancellationToken cancellationToken = default) =>
        ActivateAsync(command.Executable.Identity.DefinitionId, command.Executable.Identity.ArtifactId, command.Reference, command.SlotName,
            command.ActivationId, command.Source, command.ExpectedRevision, command.OwnershipIntent, cancellationToken);

    public ValueTask<WorkflowActivationResult> ActivateMaterialAsync(WorkflowMaterialActivationCommand command, CancellationToken cancellationToken = default) =>
        ActivateAsync(command.WorkflowDefinitionId, command.Material.Identity.ArtifactId, command.Reference, command.SlotName,
            command.ActivationId, command.Source, command.ExpectedRevision, command.OwnershipIntent, cancellationToken);

    public ValueTask<WorkflowActivationResult> DeactivateAsync(WorkflowDeactivationCommand command, CancellationToken cancellationToken = default) =>
        DeactivateAsync(command.Executable.Identity.DefinitionId, command.SlotName, command.Source, command.ExpectedRevision, cancellationToken);

    public ValueTask<WorkflowActivationResult> DeactivateMaterialAsync(WorkflowMaterialDeactivationCommand command, CancellationToken cancellationToken = default) =>
        DeactivateAsync(command.WorkflowDefinitionId, command.SlotName, command.Source, command.ExpectedRevision, cancellationToken);

    public async ValueTask<WorkflowActivationResult> EnsureServingAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken = default)
    {
        var slot = await SlotAsync(workflowDefinitionId, slotName, cancellationToken);
        return new(true, slot.ActiveActivationId is null ? WorkflowActivationOutcome.AlreadyInactive : WorkflowActivationOutcome.AlreadyActive, slot);
    }

    private async ValueTask<WorkflowActivationResult> ActivateAsync(string definitionId, string artifactId, WorkflowExecutableSourceReference candidate,
        string slotName, string activationId, WorkflowActivationSource source, long expectedRevision, WorkflowActivationOwnershipIntent intent,
        CancellationToken cancellationToken)
    {
        var slot = await SlotAsync(definitionId, slotName, cancellationToken);
        if (_failure is { } failure)
            return new(false, WorkflowActivationOutcome.Failed, slot, Diagnostic: failure.Diagnostic, FailedStep: failure.Step);
        // A takeover from another owner moves the slot even when it serves the same version.
        var takesOver = intent == WorkflowActivationOwnershipIntent.TakeOver && slot.Source is { } incumbent && !incumbent.IsSameOwnerAs(source);
        if (!takesOver && await ServedReferenceAsync(slot, cancellationToken) is { } served && served.ArtifactId == artifactId &&
            served.TenantId == candidate.TenantId && WorkflowExecutableSourceReferenceComparer.SameVersionAndSidecars(served, candidate))
            return new(true, WorkflowActivationOutcome.AlreadyActive, slot, served);

        var now = clock.GetUtcNow();
        var reference = candidate with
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
            new(definitionId, slotName, activationId, source, expectedRevision, now, intent), cancellationToken);
        if (transition.Succeeded)
            return new(true, WorkflowActivationOutcome.Activated, transition.Slot, reference, transition.ReplacedActivationId);

        await activationSwitch.TryDiscardAsync(activationId, CancellationToken.None);
        return new(false, WorkflowActivationOutcome.Conflict, transition.Slot, Conflict: transition.Conflict, Diagnostic: transition.Diagnostic);
    }

    private async ValueTask<WorkflowActivationResult> DeactivateAsync(string definitionId, string slotName, WorkflowActivationSource source,
        long expectedRevision, CancellationToken cancellationToken)
    {
        var slot = await SlotAsync(definitionId, slotName, cancellationToken);
        if (slot.ActiveActivationId is not { } activationId)
            return new(true, WorkflowActivationOutcome.AlreadyInactive, slot);

        WorkflowActivationTransition transition;
        try
        {
            transition = await activationSwitch.TryDeactivateAsync(new(definitionId, slotName, source, expectedRevision, clock.GetUtcNow()), cancellationToken);
        }
        // A cancelled call and a database that is away for a moment say nothing about the slot: they go on to the caller.
        catch (Exception exception) when (exception is not OperationCanceledException && !DatabaseFailures.IsTemporary(exception))
        {
            return new(false, WorkflowActivationOutcome.Failed, slot, Diagnostic: exception.Message, FailedStep: WorkflowActivationStep.SlotTransition);
        }
        return transition.Succeeded
            ? new(true, WorkflowActivationOutcome.Deactivated, transition.Slot, ReplacedActivationId: activationId)
            : new(false, WorkflowActivationOutcome.Conflict, transition.Slot, Conflict: transition.Conflict, Diagnostic: transition.Diagnostic);
    }

    private async ValueTask<WorkflowExecutableSourceReference?> ServedReferenceAsync(WorkflowActivationSlot slot, CancellationToken cancellationToken) =>
        slot.ActiveActivationId is { } activationId &&
        await references.FindAsync(WorkflowActivationReferenceIdentity.Create(activationId), cancellationToken) is { DeletedAt: null } live
            ? live
            : null;

    private async ValueTask<WorkflowActivationSlot> SlotAsync(string definitionId, string slotName, CancellationToken cancellationToken) =>
        await authority.FindAsync(definitionId, slotName, cancellationToken) ??
        new(WorkflowActivationSlotIdentity.Create(definitionId, slotName), definitionId, slotName, null, null, 0, clock.GetUtcNow());
}
