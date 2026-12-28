namespace Elsa.Workflows.Design.Api.Models;

internal sealed record WorkflowDefinitionVersionDetailsView(
    string Id,
    string Version,
    WorkflowDefinitionView Definition,
    WorkflowDefinitionStateView State,
    IReadOnlyCollection<WorkflowDefinitionLayoutRecordView> Layout,
    IReadOnlyCollection<ActivityPresentationRecordView> ActivityPresentation
);
