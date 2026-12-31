using Elsa.Agent.Core.Sources;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Persistence.Core;
using MinimalEndpoints;

namespace Elsa.Agent.Api.Sources;

internal sealed record AgentSourceSnapshotRead(string AgentId, string SnapshotId);

[Get("/agent/definitions/revision")]
[RequirePermission(AgentSourcePermissions.Read)]
internal sealed class ReadAgentRevision(IAgentSourceReader sources) : ApiEndpoint<AgentSourceSnapshotRead, AgentSourceRevision>
{
    public override void Configure(ApiEndpointOptions options) => options.Operation = "AgentSourceRevisionRead";

    public override async Task<AgentSourceRevision> HandleAsync(AgentSourceSnapshotRead request, CancellationToken cancellationToken) =>
        await sources.FindSourceRevisionAsync(request.AgentId, request.SnapshotId, cancellationToken) ?? throw new SourceRevisionException("not-found");
}
