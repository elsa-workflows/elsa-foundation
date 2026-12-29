namespace Elsa.Workflows.Design.Api.Models;

internal sealed record SubmittedWorkflowDefinitionView(
    WorkflowDefinitionView Definition,
    string DraftId,
    WorkflowDefinitionVersionDetailsView Version);
