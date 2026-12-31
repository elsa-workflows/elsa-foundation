using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.Rotate;

[Post("/secrets/{name}/rotate")]
[RequirePermission(SecretsPermissions.UpdateValue)]
[RequireTenant]
internal sealed class RotateSecretEndpoint(ISecretAdministration secrets) : ApiEndpoint<RotateSecretApiRequest, SecretMetadata>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsRotate";
    }

    public override async Task<SecretMetadata> HandleAsync(RotateSecretApiRequest request, CancellationToken cancellationToken)
    {
        SecretValueInUrl.Refuse(HttpContext.Request);
        return await secrets.RotateAsync(HttpContext.User.RequireTenantId(), request.Name, new RotateSecretRequest
        {
            Value = request.Value,
            ConfigurationKey = request.ConfigurationKey,
            ExpiresAt = request.ExpiresAt,
            Metadata = request.Metadata
        }, cancellationToken);
    }
}
