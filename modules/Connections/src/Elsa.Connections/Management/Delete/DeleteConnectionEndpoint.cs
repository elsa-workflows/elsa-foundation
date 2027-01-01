using Elsa.Connections.Core;
using Elsa.Connections.Core.Management.Delete;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Connections.Management.Delete;

[Delete("/connections/{name}")]
[RequirePermission(ConnectionsPermissions.Manage)]
[RequireTenant]
internal sealed class DeleteConnectionEndpoint(DeleteConnection delete) : ApiEndpoint<ConnectionByName>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ConnectionsDelete";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override async Task HandleAsync(ConnectionByName request, CancellationToken cancellationToken)
    {
        if (!await delete.HandleAsync(HttpContext.User.RequireTenantId(), request.Name, cancellationToken))
            throw new ConnectionNotFoundException();
    }
}
