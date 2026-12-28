using Elsa.Workflows.Design.Api.Models;

namespace Elsa.Workflows.Design.Api.Endpoints.Definitions.Add;

internal sealed record AddDefinition(
    string? OperationKey,
    string Name,
    string? Description,
    WorkflowDefinitionStateView? InitialState = null,
    IReadOnlyCollection<WorkflowDefinitionLayoutRecordView>? Layout = null,
    IReadOnlyCollection<ActivityPresentationRecordView>? ActivityPresentation = null,
    string? FolderId = null);
