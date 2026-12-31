using Elsa.Agent.Core.Sources;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Agent.Api.Sources;

internal sealed record AgentSourceCreate(string AgentId, string DraftId, string Name, AgentSourceContent Content);

[Post("/agent/definitions")]
[RequirePermission(AgentSourcePermissions.Manage)]
internal sealed class CreateAgentSource(IAgentSourceWriter sources) : ApiEndpoint<AgentSourceCreate, AgentSourceDraft>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "AgentSourcesCreate";
        options.Accepts = ["application/json"];
        options.BodyMode = EndpointBodyMode.RequiredWithContentType;
        options.StrictTypedParsing = true;
    }

    public override Task<AgentSourceDraft> HandleAsync(AgentSourceCreate request, CancellationToken cancellationToken) => sources.CreateAsync(request.AgentId, request.DraftId, request.Name, request.Content, cancellationToken);
}
