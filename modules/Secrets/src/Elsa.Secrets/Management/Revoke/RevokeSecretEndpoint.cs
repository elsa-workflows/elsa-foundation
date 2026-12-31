using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.Revoke;

[Post("/secrets/{name}/revoke")]
[RequirePermission(SecretsPermissions.Delete)]
[RequireTenant]
internal sealed class RevokeSecretEndpoint(ISecretAdministration secrets) : ApiEndpoint<SecretByName, SecretMetadata>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsRevoke";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override async Task<SecretMetadata> HandleAsync(SecretByName request, CancellationToken cancellationToken) =>
        await secrets.RevokeAsync(HttpContext.User.RequireTenantId(), request.Name, cancellationToken) ?? throw new SecretNotFoundException();
}
