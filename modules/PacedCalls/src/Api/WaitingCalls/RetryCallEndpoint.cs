using Elsa.Foundation.Identity.Authorization;
using Elsa.PacedCalls.Core;
using MinimalEndpoints;

namespace Elsa.PacedCalls.Api.WaitingCalls;

internal sealed record CallById(string Id);

[Post("/paced-calls/waiting-calls/{id}/retry")]
[RequirePermission(PacedCallsPermissions.Manage)]
internal sealed class RetryCallEndpoint(IPacedCallBacklog backlog, PacedCallsAudit audit) : ApiEndpoint<CallById>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "PacedCallsRetryCall";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override async Task HandleAsync(CallById request, CancellationToken cancellationToken)
    {
        (await audit.ChangeCallAsync("paced-calls.retry", request.Id, () => backlog.RetryNowAsync(request.Id, CancellationToken.None)))
            .ThrowUnlessChanged(request.Id);
    }
}
