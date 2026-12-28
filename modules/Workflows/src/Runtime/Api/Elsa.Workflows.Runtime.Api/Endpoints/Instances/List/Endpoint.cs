using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;
using MinimalEndpoints;

namespace Elsa.Workflows.Runtime.Api.Endpoints.Instances.List;

[Get("runtime/workflows/instances")]
[RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeRead)]
[RuntimeProblems("listing workflow instances")]
internal sealed class Endpoint(IWorkflowInstanceListService instances) : ApiEndpoint<ListWorkflowInstances, IReadOnlyCollection<WorkflowInstanceSummaryView>>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ListInstances";
    }

    public override async Task<IReadOnlyCollection<WorkflowInstanceSummaryView>> HandleAsync(ListWorkflowInstances request, CancellationToken cancellationToken)
    {
        var result = await instances.ListAsync(request.ForLegacyArray(), cancellationToken);
        return result.Items;
    }
}
