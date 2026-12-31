namespace Elsa.Workflows.Runtime.Core.Diagnostics;

/// <summary>
/// The fault of a step that names a workflow it may not start (spec 1255 FR-008). One code; the message carries the
/// reason, the id the step named and what to do.
/// </summary>
internal static class WorkflowTargetFault
{
    public const string Code = "dispatch.target-not-eligible";

    /// <summary>The longest part of a named id a message repeats.</summary>
    public const int MaximumIdLength = 200;

    /// <summary>The step named a blank id.</summary>
    public static string NoId() =>
        "This step named no workflow to start (reason: no-id). Give it the definition id of a published workflow, or correct the value its expression reads.";

    /// <summary>
    /// One text for an unknown id, an unpublished workflow and one published only in another tenant: the step must not
    /// reveal which.
    /// </summary>
    public static string NotPublished(string definitionId) =>
        $"No workflow with definition id '{Shorten(definitionId)}' is published in this tenant (reason: not-published). Publish that workflow, or correct the value that names it.";

    public static string Ambiguous(string definitionId) =>
        $"Workflow '{Shorten(definitionId)}' has more than one live published version (reason: ambiguous). Leave one version of it published.";

    public static string RepublishNeeded(string definitionId) =>
        $"The published version of workflow '{Shorten(definitionId)}' does not state its inputs in a form this host reads (reason: republish-needed). Publish that workflow again.";

    private static string Shorten(string definitionId) =>
        definitionId.Length > MaximumIdLength ? definitionId[..MaximumIdLength] + "…" : definitionId;
}
