namespace Elsa.Workflows.Design.Persistence.Core.Exceptions;

/// <summary>
/// Thrown when permanent deletion is requested for a workflow definition that is still published. Deleting it would
/// strand the published executable against a definition that no longer exists.
/// </summary>
public sealed class WorkflowDefinitionStillPublishedException(string definitionId, IReadOnlyCollection<string> slotNames)
    : InvalidOperationException(
        $"Workflow definition '{definitionId}' is still published" +
        (slotNames.Count == 0 ? "" : $" in slot {string.Join(", ", slotNames.Select(name => $"'{name}'"))}") +
        ". Unpublish it first, then delete it permanently.")
{
    public string DefinitionId { get; } = definitionId;

    /// <summary>The slots that hold an active publication. Empty when only a published executable is left.</summary>
    public IReadOnlyCollection<string> SlotNames { get; } = slotNames;
}
