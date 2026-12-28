using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Workflows.Publishing.Api.Authorization;
using Elsa.Workflows.Publishing.Api.Models;
using Elsa.Workflows.Publishing.Api.Services;
using MinimalEndpoints;

namespace Elsa.Workflows.Publishing.Api.Endpoints.TestRuns.Waits;

[Get("/publishing/workflow-test-runs/{testRunId}/waits")]
[RequirePermission(WorkflowPublishingPermissions.Manage)]
internal sealed class Endpoint(TestRunWaitOperations waits) : ApiEndpoint<TestRunWaitsRequest, TestRunWaitsView>
{
    public override void Configure(ApiEndpointOptions options) => options.Operation = "TestRunWaits";
    public override Task<TestRunWaitsView> HandleAsync(TestRunWaitsRequest request, CancellationToken cancellationToken) => waits.GetAsync(request.TestRunId, cancellationToken);
}
