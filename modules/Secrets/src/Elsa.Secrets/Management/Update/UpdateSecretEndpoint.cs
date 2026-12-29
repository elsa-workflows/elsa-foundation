using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.Update;

[Put("/secrets/{name}")]
[RequirePermission(SecretsPermissions.Write)]
[RequireTenant]
internal sealed class UpdateSecretEndpoint(UpdateSecret update) : ApiEndpoint<UpdateSecretApiRequest, SecretMetadata>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsUpdate";
    }

    public override async Task<SecretMetadata> HandleAsync(UpdateSecretApiRequest request, CancellationToken cancellationToken) =>
        await update.HandleAsync(HttpContext.User.RequireTenantId(), request.Name, request.DisplayName, request.Description, cancellationToken);
}
