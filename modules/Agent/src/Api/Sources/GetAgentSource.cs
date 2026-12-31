using Elsa.Agent.Core.Sources;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Persistence.Core;
using MinimalEndpoints;

namespace Elsa.Agent.Api.Sources;

internal sealed record AgentSourceRead(string AgentId, string DraftId);

[Get("/agent/definitions/draft")]
[RequirePermission(AgentSourcePermissions.Read)]
internal sealed class GetAgentSource(IAgentSourceReader sources) : ApiEndpoint<AgentSourceRead, AgentSourceDraft>
{
    public override void Configure(ApiEndpointOptions options) => options.Operation = "AgentSourcesGet";

    public override async Task<AgentSourceDraft> HandleAsync(AgentSourceRead request, CancellationToken cancellationToken) => await sources.FindAsync(request.AgentId, request.DraftId, cancellationToken) ?? throw new SourceRevisionException("not-found");
}
