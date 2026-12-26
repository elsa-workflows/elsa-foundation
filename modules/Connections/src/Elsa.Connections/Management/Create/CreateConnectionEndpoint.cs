using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Foundation.Identity.Authorization;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Connections.Management.Create;

[Post("/connections")]
[RequirePermission(ConnectionsPermissions.Manage)]
[RequireTenant]
internal sealed class CreateConnectionEndpoint(CreateConnection create) : ApiEndpoint<CreateConnectionRequest, ConnectionMetadata>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ConnectionsCreate";
        options.SuccessStatus = StatusCodes.Status201Created;
    }

    public override async Task<ConnectionMetadata> HandleAsync(CreateConnectionRequest request, CancellationToken cancellationToken) =>
        await create.HandleAsync(HttpContext.User.RequireTenantId(), request, cancellationToken);
}
