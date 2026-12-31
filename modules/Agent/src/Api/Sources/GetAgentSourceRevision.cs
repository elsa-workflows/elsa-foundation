using Elsa.Agent.Core.Sources;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Persistence.Core;
using MinimalEndpoints;

namespace Elsa.Agent.Api.Sources;

internal sealed record AgentSourceRevisionRead(string AgentId, string DraftId, string SnapshotId);

[Get("/agent/definitions/draft-revision")]
[RequirePermission(AgentSourcePermissions.Read)]
internal sealed class GetAgentSourceRevision(IAgentSourceReader sources) : ApiEndpoint<AgentSourceRevisionRead, AgentSourceRevision>
{
    public override void Configure(ApiEndpointOptions options) => options.Operation = "AgentSourcesRevisionGet";

    public override async Task<AgentSourceRevision> HandleAsync(AgentSourceRevisionRead request, CancellationToken cancellationToken) =>
        await sources.FindRevisionAsync(request.AgentId, request.DraftId, request.SnapshotId, cancellationToken) ?? throw new SourceRevisionException("not-found");
}
