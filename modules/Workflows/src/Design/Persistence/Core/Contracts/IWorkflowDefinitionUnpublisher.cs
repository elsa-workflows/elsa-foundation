using Elsa.Workflows.Design.Persistence.Core.Exceptions;

namespace Elsa.Workflows.Design.Persistence.Core.Contracts;

/// <summary>
/// Takes deleted workflow definitions out of service. Publishing implements it, because Design cannot see publications. A
/// host without Publishing has none.
/// </summary>
public interface IWorkflowDefinitionUnpublisher
{
    /// <summary>Refuses, before anything is deleted, definitions that <see cref="UnpublishDeletedAsync"/> may not unpublish.</summary>
    /// <exception cref="WorkflowDefinitionStillPublishedException">Another source put a definition in service, and only that source can withdraw it.</exception>
    Task EnsureCanUnpublishAsync(IReadOnlyCollection<string> definitionIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Unpublishes definitions whose deletion is committed from every slot, so that no trigger starts them anymore. Runs that
    /// have started keep going: they hold on to the version they started with. A failure for one definition doesn't stop the
    /// others.
    /// </summary>
    /// <exception cref="DeletedWorkflowStillPublishedException">Definitions remain in service.</exception>
    Task UnpublishDeletedAsync(IReadOnlyCollection<string> definitionIds, CancellationToken cancellationToken = default);
}
