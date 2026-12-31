using Elsa.Agent.Core.Sources;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Agent.Api.Sources;

internal sealed record AgentSourceAllHistory(string AgentId, int Skip = 0, int Take = 50);

[Get("/agent/definitions/revisions")]
[RequirePermission(AgentSourcePermissions.Read)]
internal sealed class ListAgentRevisions(IAgentSourceReader sources) : ApiEndpoint<AgentSourceAllHistory, AgentRevisionPage>
{
    public override void Configure(ApiEndpointOptions options) => options.Operation = "AgentSourceRevisionsList";

    public override Task<AgentRevisionPage> HandleAsync(AgentSourceAllHistory request, CancellationToken cancellationToken) =>
        sources.SourceHistoryAsync(request.AgentId, request.Skip, request.Take, cancellationToken);
}
