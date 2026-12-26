using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.Revoke;

[Post("/secrets/{name}/revoke")]
[RequirePermission(SecretsPermissions.Delete)]
[RequireTenant]
internal sealed class RevokeSecretEndpoint(RevokeSecret revoke) : ApiEndpoint<SecretByName, SecretMetadata>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsRevoke";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override async Task<SecretMetadata> HandleAsync(SecretByName request, CancellationToken cancellationToken) =>
        await revoke.HandleAsync(HttpContext.User.RequireTenantId(), request.Name, cancellationToken) ?? throw new SecretNotFoundException();
}
