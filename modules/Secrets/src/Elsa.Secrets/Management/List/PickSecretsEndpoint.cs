using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Management.List;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.List;

[Post("/secrets/picker")]
[RequirePermission(SecretsPermissions.Read)]
[RequireTenant]
internal sealed class PickSecretsEndpoint(ISecretAdministration secrets) : ApiEndpoint<SecretPickerRequest, SecretPickerResponse>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsPicker";
    }

    public override async Task<SecretPickerResponse> HandleAsync(SecretPickerRequest request, CancellationToken cancellationToken)
    {
        var query = new SecretQuery
        {
            Search = request.Search,
            TypeNames = request.TypeNames,
            StoreNames = request.StoreNames,
            Scope = request.Scope,
            ActiveOnly = request.ActiveOnly
        };
        var page = await secrets.ListAsync(HttpContext.User.RequireTenantId(), query, cancellationToken);
        return new SecretPickerResponse
        {
            Items = page.Items,
            HasMore = page.TotalCount > page.Items.Count,
            CanCreateInline = true
        };
    }
}
