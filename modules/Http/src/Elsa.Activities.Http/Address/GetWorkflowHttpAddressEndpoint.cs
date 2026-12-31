using Elsa.Api.Capabilities.Authorization;
using Elsa.Foundation.Identity.Authorization;
using Microsoft.Extensions.Options;
using MinimalEndpoints;

namespace Elsa.Activities.Http.Address;

[Get("/_elsa/workflow-http-address")]
[RequirePermission(ApiCapabilitiesPermissions.Read)]
internal sealed class GetWorkflowHttpAddressEndpoint(IOptions<HttpEndpointOptions> options) : ApiEndpointWithoutRequest<WorkflowHttpAddressResponse>
{
    public override void Configure(ApiEndpointOptions endpointOptions) => endpointOptions.Operation = "GetWorkflowHttpAddress";

    public override Task<WorkflowHttpAddressResponse> HandleAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new WorkflowHttpAddressResponse(HttpWorkflowEndpointsCapabilitySource.GetPublicBaseUrl(options.Value.PublicBaseUrl)));
}
