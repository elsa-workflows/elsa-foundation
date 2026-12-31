using Elsa.Foundation.Identity.Authorization;
using Elsa.PacedCalls.Core;
using MinimalEndpoints;

namespace Elsa.PacedCalls.Api.Gates;

[Post("/paced-calls/endpoints/{name}/pause")]
[RequirePermission(PacedCallsPermissions.Manage)]
internal sealed class PauseEndpoint(IPacedCallBacklog backlog, PacedCallsAudit audit) : ApiEndpoint<EndpointByName>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "PacedCallsPauseEndpoint";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override async Task HandleAsync(EndpointByName request, CancellationToken cancellationToken)
    {
        if (!await audit.ChangeEndpointAsync("paced-calls.pause", request.Name, () => backlog.PauseAsync(request.Name, CancellationToken.None)))
            throw PacedCallsApiException.NoSuchEndpoint(request.Name);
    }
}
