using Elsa.Workflows.Design.Api.Models;

namespace Elsa.Workflows.Design.Api.Endpoints.Versions.Add;

internal sealed record AddVersion(
    string? OperationKey,
    string DefinitionId,
    WorkflowDefinitionStateView State
);
