using Elsa.Connections.Management.Create;
using Elsa.Connections.Management.Delete;
using Elsa.Connections.Management.Descriptors;
using Elsa.Connections.Management.Get;
using Elsa.Connections.Management.List;
using Elsa.Connections.Management.Revoke;
using Elsa.Connections.Management.Test;
using Elsa.Connections.Management.Update;
using Elsa.Connections.OAuth;
using Microsoft.AspNetCore.Routing;
using MinimalEndpoints;

namespace Elsa.Connections;

public static class ConnectionsApi
{
    public const string OAuthCallbackPath = "/_elsa/connections/oauth/callback";

    private const string OwnerId = "Elsa.Connections";

    public static void MapConnectionsApi(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var api = endpoints.MapEndpointGroup(OwnerId, ConnectionsJsonContext.WireContext, jsonContentType: "application/json");

        ListConnectionsEndpoint.Map(api);
        CreateConnectionEndpoint.Map(api);
        GetConnectionDescriptorsEndpoint.Map(api);
        PickConnectionsEndpoint.Map(api);
        GetConnectionEndpoint.Map(api);
        UpdateConnectionEndpoint.Map(api);
        DeleteConnectionEndpoint.Map(api);
        RevokeConnectionEndpoint.Map(api);
        TestConnectionEndpoint.Map(api);
        GetOAuthRedirectUriEndpoint.Map(api);
        BeginOAuthAuthorizationEndpoint.Map(api);
        OAuthCallbackEndpoint.Map(endpoints);
    }
}
