using Elsa.Connections.Core;
using Elsa.Connections.Core.Management.Update;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Connections.Management.Update;

[Put("/connections/{name}")]
[RequirePermission(ConnectionsPermissions.Manage)]
[RequireTenant]
internal sealed class UpdateConnectionEndpoint(UpdateConnection update) : ApiEndpoint<UpdateConnectionRequest, ConnectionMetadata>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ConnectionsUpdate";
    }

    public override async Task<ConnectionMetadata> HandleAsync(UpdateConnectionRequest request, CancellationToken cancellationToken) =>
        await update.HandleAsync(HttpContext.User.RequireTenantId(), request.Name, request, cancellationToken) ?? throw new ConnectionNotFoundException();
}
