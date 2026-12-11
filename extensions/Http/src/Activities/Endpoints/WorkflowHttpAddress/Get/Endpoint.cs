using Elsa.Activities.Http.Capabilities;
using Elsa.Activities.Http.Options;
using Elsa.Api.AspNetCore;
using Elsa.Api.Capabilities.Authorization;
using Elsa.Foundation.Identity.Authorization;
using Microsoft.Extensions.Options;
using MinimalEndpoints;

namespace Elsa.Activities.Http.Endpoints.WorkflowHttpAddress.Get;

[Get("/_elsa/workflow-http-address")]
[RequirePermission(ApiCapabilitiesPermissions.Read)]
public sealed class Endpoint(IOptions<HttpEndpointOptions> options) : ApiEndpointWithoutRequest<WorkflowHttpAddressResponse>
{
    public override void Configure(ApiEndpointOptions endpointOptions) => endpointOptions.Operation = "GetWorkflowHttpAddress";

    public override Task<WorkflowHttpAddressResponse> HandleAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new WorkflowHttpAddressResponse(HttpWorkflowEndpointsCapabilitySource.GetPublicBaseUrl(options.Value.PublicBaseUrl)));
}
