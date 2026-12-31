using Elsa.Agent.Core.Sources;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Agent.Api.Sources;

internal sealed record AgentSourceFork(string AgentId, string DraftId, string SnapshotId, string NewAgentId, string NewDraftId, string Name);

[Post("/agent/definitions/forks")]
[RequirePermission(AgentSourcePermissions.Manage)]
internal sealed class ForkAgentSource(IAgentSourceWriter sources) : ApiEndpoint<AgentSourceFork, AgentSourceDraft>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "AgentSourcesFork";
        options.Accepts = ["application/json"];
        options.BodyMode = EndpointBodyMode.RequiredWithContentType;
        options.StrictTypedParsing = true;
    }

    public override Task<AgentSourceDraft> HandleAsync(AgentSourceFork request, CancellationToken cancellationToken) =>
        sources.ForkAsync(request.AgentId, request.DraftId, request.SnapshotId, request.NewAgentId, request.NewDraftId, request.Name, cancellationToken);
}
