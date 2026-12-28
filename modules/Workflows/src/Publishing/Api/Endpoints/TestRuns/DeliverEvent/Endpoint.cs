using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Workflows.Publishing.Api.Authorization;
using Elsa.Workflows.Publishing.Api.Models;
using Elsa.Workflows.Publishing.Api.Services;
using MinimalEndpoints;

namespace Elsa.Workflows.Publishing.Api.Endpoints.TestRuns.DeliverEvent;

[Post("/publishing/workflow-test-runs/{testRunId}/events")]
[RequirePermission(WorkflowPublishingPermissions.Manage)]
internal sealed class Endpoint(TestRunWaitOperations waits) : ApiEndpoint<TestRunEventRequest, TestRunEventView>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "TestRunDeliverEvent";
        options.Accepts = ["application/json"];
        options.BodyMode = EndpointBodyMode.RequiredWithContentType;
    }
    public override Task<TestRunEventView> HandleAsync(TestRunEventRequest request, CancellationToken cancellationToken) => waits.DeliverAsync(request, cancellationToken);
}
