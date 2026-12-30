using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Handlers;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Refuses to put a deleted workflow in service. Checked under the definition's lock, so that a deletion can rely on it: once
/// the workflow is deleted, no publish or restore brings it back.
/// </summary>
internal static class DeletedWorkflowRefusal
{
    public static void ThrowIfDeleted(WorkflowDefinitionVersion version)
    {
        if (version.Definition?.DeletedAt is not null)
            throw new PublicationActivationException(new PublicationFailure(PublicationFailureCodes.WorkflowDeleted,
                $"Workflow definition '{version.DefinitionId}' is in the recycle bin. Restore it before you publish it."));
    }
}
