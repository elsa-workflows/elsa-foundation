using Elsa.Workflows.Design.Api.Models;

namespace Elsa.Workflows.Design.Api.Endpoints.Definitions.Submit;

internal sealed record SubmitDefinition(
    string? OperationKey,
    string Name,
    string? Description,
    WorkflowDefinitionStateView State);
