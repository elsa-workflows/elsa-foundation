using Elsa.Connections.Core;
using Elsa.Connections.Core.Management.Get;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Connections.Management.Get;

[Get("/connections/{name}")]
[RequireAnyPermission(ConnectionsApi.WorkflowDesignRead, ConnectionsPermissions.Manage)]
[RequireTenant]
internal sealed class GetConnectionEndpoint(GetConnection get) : ApiEndpoint<ConnectionByName, ConnectionMetadata>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ConnectionsGet";
    }

    public override async Task<ConnectionMetadata> HandleAsync(ConnectionByName request, CancellationToken cancellationToken) =>
        await get.HandleAsync(HttpContext.User.RequireTenantId(), request.Name, cancellationToken) ?? throw new ConnectionNotFoundException();
}
