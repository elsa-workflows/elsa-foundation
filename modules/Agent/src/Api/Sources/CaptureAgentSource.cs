using Elsa.Agent.Core.Sources;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Agent.Api.Sources;

internal sealed record AgentSourceCapture(string AgentId, string DraftId, long ExpectedRevision, string OperationId);

[Post("/agent/definitions/captures")]
[RequirePermission(AgentSourcePermissions.Manage)]
internal sealed class CaptureAgentSource(IAgentSourceWriter sources) : ApiEndpoint<AgentSourceCapture, AgentSourceRevision>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "AgentSourcesCapture";
        options.Accepts = ["application/json"];
        options.BodyMode = EndpointBodyMode.RequiredWithContentType;
        options.StrictTypedParsing = true;
    }

    public override Task<AgentSourceRevision> HandleAsync(AgentSourceCapture request, CancellationToken cancellationToken) => sources.CaptureAsync(request.AgentId, request.DraftId, request.ExpectedRevision, request.OperationId, cancellationToken);
}
