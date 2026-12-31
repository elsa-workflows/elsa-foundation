using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Stores;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.Test;

[Post("/secrets/{name}/test")]
[RequirePermission(SecretsPermissions.Test)]
[RequireTenant]
internal sealed class TestSecretEndpoint(ISecretAdministration secrets) : ApiEndpoint<SecretByName, SecretTestResult>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsTest";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override Task<SecretTestResult> HandleAsync(SecretByName request, CancellationToken cancellationToken) =>
        secrets.TestAsync(HttpContext.User.RequireTenantId(), request.Name, cancellationToken);
}
