using Microsoft.AspNetCore.Routing;
using MinimalEndpoints;

namespace Elsa.Agent.Api;

/// <summary>Maps the agent authoring reads. Credentials stay in Connections; nothing here returns a secret or opens an inference client.</summary>
internal static class AgentApi
{
    internal const string OwnerId = "Elsa.Agent.Api";
    internal const string ModelProvidersRoute = "agent/model-providers";
    internal const string ModelCapabilitiesRoute = "agent/model-capabilities";

    // Reading what a model supports is part of authoring an agent's implementation payload.
    internal const string AuthorProvider = "activities/design:author";
    internal const string DesignManage = "activities/design:manage";

    public static void MapAgentApi(IEndpointRouteBuilder endpoints) =>
        endpoints.MapEndpointGroup(OwnerId, AgentApiJsonContext.WireContext, jsonContentType: "application/json")
            .MapEndpointsFrom(typeof(AgentApi).Assembly);
}
