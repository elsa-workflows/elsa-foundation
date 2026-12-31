using Elsa.Foundation.Identity.Authorization;
using Elsa.PacedCalls.Core;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.PacedCalls.Api.WaitingCalls;

internal sealed record RejectCallRequest(string Id, string? Reason);

[Post("/paced-calls/waiting-calls/{id}/reject")]
[RequirePermission(PacedCallsPermissions.Manage)]
internal sealed class RejectCallEndpoint(IPacedCallBacklog backlog, PacedCallsAudit audit) : ApiEndpoint<RejectCallRequest>
{
    private const int MaxReasonLength = 500;

    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "PacedCallsRejectCall";
        options.Accepts = ["application/json"];
        options.BodyMode = EndpointBodyMode.Required;
    }

    public override async Task HandleAsync(RejectCallRequest request, CancellationToken cancellationToken)
    {
        // PostgreSQL can't store a NUL character.
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > MaxReasonLength || request.Reason.Contains('\0'))
            throw new PacedCallsApiException(StatusCodes.Status400BadRequest, $"reason needs 1 to {MaxReasonLength} characters, and no NUL character.");
        (await audit.ChangeCallAsync("paced-calls.reject", request.Id, () => backlog.RejectAsync(request.Id, request.Reason, CancellationToken.None)))
            .ThrowUnlessChanged(request.Id);
    }
}
