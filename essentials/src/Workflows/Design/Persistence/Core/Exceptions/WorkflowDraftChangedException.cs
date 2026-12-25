namespace Elsa.Workflows.Design.Persistence.Core.Exceptions;

/// <summary>
/// Thrown by <c>IPromoteDraftToVersionCommand</c>, and by <c>IUpdateDraftCommand</c> when its caller names the revision it
/// read, when the draft under the lock is no longer what the caller read. Nothing is written. The caller reads the draft
/// again and retries (a conflict, 409).
/// </summary>
/// <remarks>
/// This is a storage-integrity compare-and-set, not a rule: it knows nothing about what the caller
/// checked, only that the draft changed.
/// </remarks>
public sealed class WorkflowDraftChangedException(string draftId)
    : InvalidOperationException($"Workflow draft '{draftId}' changed after it was read. Read the draft again and retry.")
{
    /// <summary>The id of the draft that changed after it was read.</summary>
    public string DraftId { get; } = draftId;
}
