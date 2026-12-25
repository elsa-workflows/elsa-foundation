using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.List;

[Post("/secrets/picker")]
[RequirePermission(SecretsPermissions.Read)]
[RequireTenant]
internal sealed class PickSecretsEndpoint(ListSecrets list) : ApiEndpoint<SecretPickerRequest, SecretPickerResponse>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsPicker";
    }

    public override async Task<SecretPickerResponse> HandleAsync(SecretPickerRequest request, CancellationToken cancellationToken)
    {
        var page = await list.HandleAsync(HttpContext.User.RequireTenantId(), new SecretQuery(
            request.Search,
            TypeNames: request.TypeNames,
            StoreNames: request.StoreNames,
            Scope: request.Scope,
            ActiveOnly: request.ActiveOnly,
            PageSize: 50), cancellationToken);
        return new SecretPickerResponse { Items = page.Items, CanCreateInline = true };
    }
}
