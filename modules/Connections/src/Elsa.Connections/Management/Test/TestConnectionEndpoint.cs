using Elsa.Connections.Core;
using Elsa.Connections.Core.Management.Test;
using Elsa.Connections.Core.Types;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Connections.Management.Test;

[Post("/connections/{name}/test")]
[RequirePermission(ConnectionsPermissions.Test)]
[RequireTenant]
internal sealed class TestConnectionEndpoint(TestConnection test) : ApiEndpoint<ConnectionByName, ConnectionTestResult>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ConnectionsTest";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override Task<ConnectionTestResult> HandleAsync(ConnectionByName request, CancellationToken cancellationToken) =>
        test.HandleAsync(HttpContext.User.RequireTenantId(), request.Name, cancellationToken);
}
