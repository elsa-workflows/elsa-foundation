using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Management.Create;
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

    public override Task<ConnectionMetadata> HandleAsync(CreateConnectionRequest request, CancellationToken cancellationToken) =>
        create.HandleAsync(HttpContext.User.RequireTenantId(), request, cancellationToken);
}
