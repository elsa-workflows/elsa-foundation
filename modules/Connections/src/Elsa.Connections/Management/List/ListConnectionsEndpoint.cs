using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Management.List;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Connections.Management.List;

[Get("/connections")]
[RequireAnyPermission(ConnectionsApi.WorkflowDesignRead, ConnectionsPermissions.Manage)]
[RequireTenant]
internal sealed class ListConnectionsEndpoint(ListConnections list) : ApiEndpoint<ListConnectionsRequest, ListConnectionsResponse>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ConnectionsList";
        options.StrictTypedParsing = true;
    }

    public override async Task<ListConnectionsResponse> HandleAsync(ListConnectionsRequest request, CancellationToken cancellationToken)
    {
        var items = await list.HandleAsync(HttpContext.User.RequireTenantId(), new ConnectionQuery
        {
            Search = request.Search,
            TypeName = request.TypeName,
            AuthScheme = request.AuthScheme,
            PageSize = request.PageSize is > 0 and var size ? size : 50
        }, cancellationToken);
        return new ListConnectionsResponse { Items = items };
    }
}
