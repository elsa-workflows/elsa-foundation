using Elsa.Agent.Core.Sources;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Agent.Api.Sources;

internal sealed record AgentSourceDiscard(string AgentId, string DraftId, long ExpectedRevision);

[Post("/agent/definitions/discard")]
[RequirePermission(AgentSourcePermissions.Manage)]
internal sealed class DiscardAgentSource(IAgentSourceWriter sources) : ApiEndpoint<AgentSourceDiscard, bool>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "AgentSourcesDiscard";
        options.Accepts = ["application/json"];
        options.BodyMode = EndpointBodyMode.RequiredWithContentType;
        options.StrictTypedParsing = true;
    }

    public override async Task<bool> HandleAsync(AgentSourceDiscard request, CancellationToken cancellationToken)
    {
        await sources.DiscardAsync(request.AgentId, request.DraftId, request.ExpectedRevision, cancellationToken);
        return true;
    }
}
