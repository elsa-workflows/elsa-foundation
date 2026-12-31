using Elsa.Foundation.Identity.Authorization;
using Elsa.PacedCalls.Core;
using MinimalEndpoints;

namespace Elsa.PacedCalls.Api.Gates;

[Post("/paced-calls/endpoints/{name}/resume")]
[RequirePermission(PacedCallsPermissions.Manage)]
internal sealed class ResumeEndpoint(IPacedCallBacklog backlog, PacedCallsAudit audit) : ApiEndpoint<EndpointByName>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "PacedCallsResumeEndpoint";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override async Task HandleAsync(EndpointByName request, CancellationToken cancellationToken)
    {
        if (!await audit.ChangeEndpointAsync("paced-calls.resume", request.Name, () => backlog.ResumeAsync(request.Name, CancellationToken.None)))
            throw PacedCallsApiException.NoSuchEndpoint(request.Name);
    }
}
