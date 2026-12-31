using Elsa.Agent.Core.Sources;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Agent.Api.Sources;

internal sealed record AgentSourceHistory(string AgentId, string DraftId, int Skip = 0, int Take = 100);

[Get("/agent/definitions/draft-revisions")]
[RequirePermission(AgentSourcePermissions.Read)]
internal sealed class ListAgentSourceHistory(IAgentSourceReader sources) : ApiEndpoint<AgentSourceHistory, IReadOnlyList<AgentSourceRevision>>
{
    public override void Configure(ApiEndpointOptions options) => options.Operation = "AgentSourcesHistory";

    public override Task<IReadOnlyList<AgentSourceRevision>> HandleAsync(AgentSourceHistory request, CancellationToken cancellationToken) => sources.HistoryAsync(request.AgentId, request.DraftId, request.Skip, request.Take, cancellationToken);
}
