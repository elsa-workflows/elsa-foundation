using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Management.List;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.List;

[Get("/secrets")]
[RequirePermission(SecretsPermissions.Read)]
[RequireTenant]
internal sealed class ListSecretsEndpoint(ISecretAdministration secrets) : ApiEndpoint<SecretQuery, ListSecretsResponse>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsList";
        options.StrictTypedParsing = true;
    }

    public override async Task<ListSecretsResponse> HandleAsync(SecretQuery request, CancellationToken cancellationToken) =>
        ListSecretsResponse.FromPage(await secrets.ListAsync(HttpContext.User.RequireTenantId(), request, cancellationToken));
}
