using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;

namespace Elsa.Workflows.Design.Persistence.Core.Contracts;

/// <summary>
/// Checks what the design store cannot see: whether a publication, a run or another workflow still uses a version.
/// <see cref="IDeleteWorkflowDefinitionVersionCommand"/> deletes nothing on a host without this check.
/// </summary>
public interface IWorkflowVersionDeletionGuard
{
    /// <exception cref="WorkflowVersionInUseException">Something still uses the version.</exception>
    /// <exception cref="WorkflowVersionDeletionUnavailableException">This host cannot tell.</exception>
    Task EnsureCanDeleteAsync(WorkflowDefinitionVersion version, CancellationToken cancellationToken = default);
}
