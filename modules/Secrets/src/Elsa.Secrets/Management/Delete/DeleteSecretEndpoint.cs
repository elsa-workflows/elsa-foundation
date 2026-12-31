using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core.Management;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.Delete;

[Delete("/secrets/{name}")]
[RequirePermission(SecretsPermissions.Delete)]
[RequireTenant]
internal sealed class DeleteSecretEndpoint(ISecretAdministration secrets) : ApiEndpoint<SecretByName>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsDelete";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override async Task HandleAsync(SecretByName request, CancellationToken cancellationToken)
    {
        if (!await secrets.DeleteAsync(HttpContext.User.RequireTenantId(), request.Name, expectedOwnerId: null, cancellationToken))
            throw new SecretNotFoundException();
    }
}
