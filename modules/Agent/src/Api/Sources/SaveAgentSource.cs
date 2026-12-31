using Elsa.Agent.Core.Sources;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Agent.Api.Sources;

internal sealed record AgentSourceSave(string AgentId, string DraftId, long ExpectedRevision, string Name, AgentSourceContent Content);

[Put("/agent/definitions/draft")]
[RequirePermission(AgentSourcePermissions.Manage)]
internal sealed class SaveAgentSource(IAgentSourceWriter sources) : ApiEndpoint<AgentSourceSave, AgentSourceDraft>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "AgentSourcesSave";
        options.Accepts = ["application/json"];
        options.BodyMode = EndpointBodyMode.RequiredWithContentType;
        options.StrictTypedParsing = true;
    }

    public override Task<AgentSourceDraft> HandleAsync(AgentSourceSave request, CancellationToken cancellationToken) =>
        sources.SaveAsync(request.AgentId, request.DraftId, request.ExpectedRevision, request.Name, request.Content, cancellationToken);
}
