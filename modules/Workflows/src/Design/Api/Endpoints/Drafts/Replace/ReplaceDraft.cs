using Elsa.Workflows.Design.Api.Models;

namespace Elsa.Workflows.Design.Api.Endpoints.Drafts.Replace;

internal sealed record ReplaceDraft(
    string? OperationKey,
    string DraftId,
    WorkflowDefinitionStateView State,
    IReadOnlyCollection<WorkflowDefinitionLayoutRecordView>? Layout = null,
    IReadOnlyCollection<ActivityPresentationRecordView>? ActivityPresentation = null);
