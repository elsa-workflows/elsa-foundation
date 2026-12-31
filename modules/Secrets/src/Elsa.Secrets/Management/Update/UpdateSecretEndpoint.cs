using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.Update;

[Put("/secrets/{name}")]
[RequirePermission(SecretsPermissions.Write)]
[RequireTenant]
internal sealed class UpdateSecretEndpoint(ISecretAdministration secrets) : ApiEndpoint<UpdateSecretApiRequest, SecretMetadata>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsUpdate";
    }

    public override Task<SecretMetadata> HandleAsync(UpdateSecretApiRequest request, CancellationToken cancellationToken) =>
        secrets.UpdateAsync(HttpContext.User.RequireTenantId(), request.Name, request.DisplayName, request.Description, cancellationToken);
}
