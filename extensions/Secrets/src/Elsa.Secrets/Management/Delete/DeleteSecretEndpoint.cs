using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.Delete;

[Delete("/secrets/{name}")]
[RequirePermission(SecretsPermissions.Delete)]
[RequireTenant]
internal sealed class DeleteSecretEndpoint(DeleteSecret delete) : ApiEndpoint<SecretByName>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsDelete";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override async Task HandleAsync(SecretByName request, CancellationToken cancellationToken)
    {
        if (!await delete.HandleAsync(HttpContext.User.RequireTenantId(), request.Name, cancellationToken))
            throw new SecretNotFoundException();
    }
}
