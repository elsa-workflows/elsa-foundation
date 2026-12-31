using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.Get;

[Get("/secrets/{name}")]
[RequirePermission(SecretsPermissions.Read)]
[RequireTenant]
internal sealed class GetSecretEndpoint(ISecretAdministration secrets) : ApiEndpoint<SecretByName, SecretMetadata>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsGet";
    }

    public override async Task<SecretMetadata> HandleAsync(SecretByName request, CancellationToken cancellationToken) =>
        await secrets.FindAsync(HttpContext.User.RequireTenantId(), request.Name, cancellationToken) ?? throw new SecretNotFoundException();
}
