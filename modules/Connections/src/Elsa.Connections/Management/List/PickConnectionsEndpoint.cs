using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Management.List;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Connections.Management.List;

[Post("/connections/picker")]
[RequireAnyPermission(ConnectionsApi.WorkflowDesignRead, ConnectionsPermissions.Manage)]
[RequireTenant]
internal sealed class PickConnectionsEndpoint(ListConnections list) : ApiEndpoint<ConnectionPickerRequest, ConnectionPickerResponse>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ConnectionsPicker";
    }

    public override async Task<ConnectionPickerResponse> HandleAsync(ConnectionPickerRequest request, CancellationToken cancellationToken)
    {
        var items = await list.HandleAsync(HttpContext.User.RequireTenantId(), new ConnectionQuery
        {
            Search = request.Search,
            TypeName = request.TypeName,
            PageSize = 50
        }, cancellationToken);
        return new ConnectionPickerResponse { Items = items };
    }
}
