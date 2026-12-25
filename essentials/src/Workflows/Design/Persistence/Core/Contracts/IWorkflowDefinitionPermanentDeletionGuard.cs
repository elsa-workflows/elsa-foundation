using Elsa.Workflows.Design.Persistence.Core.Exceptions;

namespace Elsa.Workflows.Design.Persistence.Core.Contracts;

/// <summary>
/// Preflight veto point evaluated by <see cref="IDeleteWorkflowDefinitionPermanentlyCommand"/> implementations
/// before any row is removed. Other verticals contribute implementations for state the design store cannot see;
/// e.g. publishing refuses deletion while the definition still holds an active publication slot or a live
/// Published executable reference, because hard-deleting the design rows would strand that runtime state.
/// Contributing a veto here does not by itself make permanent deletion available: that needs the publication
/// check, <see cref="IWorkflowDefinitionPublicationDeletionGuard"/>.
/// </summary>
public interface IWorkflowDefinitionPermanentDeletionGuard
{
    /// <summary>
    /// Throws when the definition must not be permanently deleted yet. The design API answers an exception it knows,
    /// such as <see cref="WorkflowDefinitionStillPublishedException"/>, with its reason, and any other with a server error.
    /// </summary>
    Task EnsureCanDeleteAsync(string definitionId, CancellationToken cancellationToken = default);
}
