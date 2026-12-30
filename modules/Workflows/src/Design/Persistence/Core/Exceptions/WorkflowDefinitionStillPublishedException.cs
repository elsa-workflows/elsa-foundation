namespace Elsa.Workflows.Design.Persistence.Core.Exceptions;

/// <summary>
/// Thrown when a workflow definition cannot be deleted because it is still published. Deleting it permanently would
/// strand the published executable against a definition that no longer exists.
/// </summary>
public sealed class WorkflowDefinitionStillPublishedException : InvalidOperationException
{
    public WorkflowDefinitionStillPublishedException(string definitionId, IReadOnlyCollection<string> slotNames)
        : base($"{Describe(definitionId, slotNames)} Unpublish it first, then delete it permanently.")
    {
        DefinitionId = definitionId;
        SlotNames = slotNames;
    }

    /// <summary>The deletion tried to unpublish the slot, and <paramref name="reason"/> says why that failed.</summary>
    public WorkflowDefinitionStillPublishedException(string definitionId, string slotName, Exception reason)
        : base($"{Describe(definitionId, [slotName])} {reason.Message}", reason)
    {
        DefinitionId = definitionId;
        SlotNames = [slotName];
    }

    public string DefinitionId { get; }

    /// <summary>The slots that still serve the workflow.</summary>
    public IReadOnlyCollection<string> SlotNames { get; }

    private static string Describe(string definitionId, IReadOnlyCollection<string> slotNames) =>
        $"Workflow definition '{definitionId}' is still published in slot {string.Join(", ", slotNames.Select(name => $"'{name}'"))}.";
}
