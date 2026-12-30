using Elsa.Tasks.Core;
using Elsa.Tasks.Core.Attributes;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// At shell start, unpublishes workflows that are deleted but still in service: a source reconciler deleted them just before,
/// or the process stopped, or unpublishing failed, after their deletion was committed.
/// </summary>
/// <remarks>
/// Runs after the startup reconcilers, like <see cref="CompleteInterruptedPublicationsStartupTask"/>. A host without a
/// workflow design store has no deleted workflows. Failures are logged and never stop the shell from starting.
/// </remarks>
[Order(5)]
internal sealed class UnpublishDeletedWorkflowsStartupTask(
    OccupiedActivationSlots occupiedSlots,
    IWorkflowDefinitionUnpublisher unpublisher,
    ILogger<UnpublishDeletedWorkflowsStartupTask> logger,
    IWorkflowDefinitionStore? definitions = null) : IStartupTask
{
    public Task ExecuteAsync(CancellationToken cancellationToken) =>
        definitions is null
            ? Task.CompletedTask
            : occupiedSlots.VisitAsync(
                async (slot, cancellation) =>
                {
                    if (slot.IsOwnedByPublishing() && await definitions.FindByIdAsync(slot.WorkflowDefinitionId, cancellation) is { DeletedAt: not null })
                        await unpublisher.UnpublishDeletedAsync([slot.WorkflowDefinitionId], cancellation);
                },
                exception => logger.LogError(exception, "Deleted workflows that are still published could not be looked up at shell start"),
                (slot, exception) => logger.LogError(
                    exception, "Workflow definition {DefinitionId} could not be unpublished, or checked for being deleted but still published", slot.WorkflowDefinitionId),
                cancellationToken);
}
