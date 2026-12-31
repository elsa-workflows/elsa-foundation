using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Stores;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.Create;

[Post("/secrets")]
[RequirePermission(SecretsPermissions.Write)]
[RequireTenant]
internal sealed class CreateSecretEndpoint(ISecretAdministration secrets) : ApiEndpoint<CreateSecretRequest, SecretMetadata>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsCreate";
        options.SuccessStatus = StatusCodes.Status201Created;
    }

    public override async Task<SecretMetadata> HandleAsync(CreateSecretRequest request, CancellationToken cancellationToken)
    {
        SecretValueInUrl.Refuse(HttpContext.Request);
        try
        {
            return await secrets.CreateAsync(HttpContext.User.RequireTenantId(), request, cancellationToken);
        }
        catch (SecretStoreConfigurationException exception)
        {
            // Only here the caller chose the store and the type. For a stored secret, a missing one is a fault of the host.
            throw new InvalidSecretException(exception.Message);
        }
    }
}
