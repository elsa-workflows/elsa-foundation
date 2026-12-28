using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows.Design.Api.Models;

internal sealed record WorkflowDefinitionDetailsView(
    WorkflowDefinitionView Definition,
    WorkflowDraftView? Draft,
    IEnumerable<WorkflowDefinitionVersionSummary> Versions
);
