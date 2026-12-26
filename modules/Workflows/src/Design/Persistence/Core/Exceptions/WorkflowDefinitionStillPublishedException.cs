namespace Elsa.Workflows.Design.Persistence.Core.Exceptions;

/// <summary>
/// Thrown when permanent deletion is requested for a workflow definition that is still published. Deleting it would
/// strand the published executable against a definition that no longer exists.
/// </summary>
public sealed class WorkflowDefinitionStillPublishedException(string definitionId, IReadOnlyCollection<string> slotNames)
    : InvalidOperationException(Describe(definitionId, slotNames))
{
    public string DefinitionId { get; } = definitionId;

    /// <summary>The slots to unpublish. Empty when an interrupted unpublish left only the published executable.</summary>
    public IReadOnlyCollection<string> SlotNames { get; } = slotNames;

    // Unpublishing an inactive slot again changes nothing. The next publication in the slot retires what was left behind.
    private static string Describe(string definitionId, IReadOnlyCollection<string> slotNames) => slotNames.Count == 0
        ? $"Workflow definition '{definitionId}' still has a published executable, because an earlier unpublish did not finish. " +
          "Publish it again in the same slot, unpublish it, and then delete it permanently."
        : $"Workflow definition '{definitionId}' is still published in slot {string.Join(", ", slotNames.Select(name => $"'{name}'"))}. " +
          "Unpublish it first, then delete it permanently.";
}
