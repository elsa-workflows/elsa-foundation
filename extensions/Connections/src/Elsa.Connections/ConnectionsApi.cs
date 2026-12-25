using Microsoft.AspNetCore.Routing;
using MinimalEndpoints;

namespace Elsa.Connections;

public static class ConnectionsApi
{
    internal const string OwnerId = "Elsa.Connections";
    public const string OAuthCallbackPath = "/_elsa/connections/oauth/callback";

    // Listing connections is implied by Workflow Design's read permission, which that domain owns and contributes, or by
    // connections:manage, since whoever manages connections must see them. Connections does not reference the Workflow
    // Design API, so it names that permission here; an architecture test (EndpointSecurityTests) compares this with the
    // owner's declaration.
    internal const string WorkflowDesignRead = "workflows/design:read";

    public static void MapConnectionsApi(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapEndpointGroup(OwnerId, ConnectionsJsonContext.WireContext, jsonContentType: "application/json")
            .MapEndpointsFrom(typeof(ConnectionsApi).Assembly);
    }
}
