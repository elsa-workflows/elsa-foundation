using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Design.Persistence.Core.Models;

namespace Elsa.Workflows.Design.Persistence.Core.Contracts;

/// <summary>Deletes one older version of a workflow definition, with its layout.</summary>
/// <remarks>
/// The latest version stays, because the next version number follows from it: without it, a number would come back with
/// other content. So a source that still holds a deleted version does not import it again either, because a source only
/// adds versions newer than the latest.
/// </remarks>
public interface IDeleteWorkflowDefinitionVersionCommand
{
    /// <exception cref="WorkflowVersionInUseException">The version is the latest, or something still uses it.</exception>
    /// <exception cref="WorkflowVersionDeletionUnavailableException">This host cannot tell whether something still uses the version.</exception>
    Task Execute(DesignOperationKey operationKey, string versionId, CancellationToken cancellationToken = default);
}
