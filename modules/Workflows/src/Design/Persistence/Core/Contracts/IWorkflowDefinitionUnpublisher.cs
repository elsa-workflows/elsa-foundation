using Elsa.Workflows.Design.Persistence.Core.Exceptions;

namespace Elsa.Workflows.Design.Persistence.Core.Contracts;

/// <summary>
/// Takes deleted workflow definitions out of service. Publishing implements it, because Design cannot see publications. A
/// host without Publishing has none.
/// </summary>
public interface IWorkflowDefinitionUnpublisher
{
    /// <summary>
    /// Unpublishes the definitions from every slot, so that no trigger starts them anymore. Runs that have started keep going:
    /// they hold on to the version they started with.
    /// </summary>
    /// <exception cref="WorkflowDefinitionStillPublishedException">A slot could not be unpublished, for instance because another source owns it.</exception>
    Task UnpublishAsync(IReadOnlyCollection<string> definitionIds, CancellationToken cancellationToken = default);
}
