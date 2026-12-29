using Elsa.Workflows.Design.Persistence.Core.Models;

namespace Elsa.Workflows.Design.Persistence.Core.Constants;

public static class WorkflowDesignPersistenceLockKeys
{
    public static string DraftKey(string draftId) => $"workflow-draft:{draftId}";

    /// <summary>
    /// Serializes operations that read-compute-write against a definition's version list (e.g. adding a version, issue #404),
    /// the changes of its publications, and its deletion. Runtime lock name only — not a persisted identifier.
    /// </summary>
    public static string DefinitionKey(string definitionId) =>
        $"workflow-definition:{WorkflowDefinitionIdentity.Fold(definitionId)}";
}
