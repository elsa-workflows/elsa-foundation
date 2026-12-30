namespace Elsa.Workflows.Design.Persistence.Core.Exceptions;

/// <summary>
/// Thrown when a workflow definition cannot be deleted because it is still published, and deleting it would leave its
/// published executable in service.
/// </summary>
public sealed class WorkflowDefinitionStillPublishedException(string definitionId, IReadOnlyCollection<string> slotNames, string whatToDo)
    : InvalidOperationException(
        $"Workflow definition '{definitionId}' is still published in slot {string.Join(", ", slotNames.Select(name => $"'{name}'"))}. {whatToDo}")
{
    public string DefinitionId { get; } = definitionId;

    /// <summary>The slots to unpublish.</summary>
    public IReadOnlyCollection<string> SlotNames { get; } = slotNames;
}
