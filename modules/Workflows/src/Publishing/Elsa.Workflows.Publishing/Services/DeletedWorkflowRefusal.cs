using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Handlers;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Refuses to put a deleted workflow in service. Called under the definition's lock, so that a deletion can rely on it: once
/// the workflow is deleted, no publish or restore brings it back.
/// </summary>
internal static class DeletedWorkflowRefusal
{
    public static async Task ThrowIfDeletedAsync(IWorkflowDefinitionVersionStore versions, string versionId, CancellationToken cancellationToken)
    {
        if (await versions.IsDefinitionDeletedAsync(versionId, cancellationToken))
            throw new PublicationActivationException(new PublicationFailure(PublicationFailureCodes.WorkflowDeleted,
                "This workflow is in the recycle bin. Restore it before you publish it."));
    }
}
