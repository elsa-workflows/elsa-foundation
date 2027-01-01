using Elsa.Connections.Core;
using Elsa.Connections.Core.Management.Revoke;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Connections.Management.Revoke;

[Post("/connections/{name}/revoke")]
[RequirePermission(ConnectionsPermissions.Manage)]
[RequireTenant]
internal sealed class RevokeConnectionEndpoint(RevokeConnection revoke) : ApiEndpoint<ConnectionByName, ConnectionMetadata>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ConnectionsRevoke";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override async Task<ConnectionMetadata> HandleAsync(ConnectionByName request, CancellationToken cancellationToken) =>
        await revoke.HandleAsync(HttpContext.User.RequireTenantId(), request.Name, cancellationToken) ?? throw new ConnectionNotFoundException();
}
