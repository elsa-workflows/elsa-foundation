using Elsa.Agent.Core.Sources;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Agent.Api.Sources;

internal sealed record AgentSourceList(string? Search = null, int Skip = 0, int Take = 50);

[Get("/agent/definitions")]
[RequirePermission(AgentSourcePermissions.Read)]
internal sealed class ListAgentSources(IAgentSourceReader sources) : ApiEndpoint<AgentSourceList, AgentDefinitionPage>
{
    public override void Configure(ApiEndpointOptions options) => options.Operation = "AgentSourcesList";

    public override Task<AgentDefinitionPage> HandleAsync(AgentSourceList request, CancellationToken cancellationToken) => sources.ListDefinitionsAsync(request.Search, request.Skip, request.Take, cancellationToken);
}
