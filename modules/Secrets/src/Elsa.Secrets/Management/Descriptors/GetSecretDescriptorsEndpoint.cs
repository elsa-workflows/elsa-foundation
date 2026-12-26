using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Scopes;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using MinimalEndpoints;

namespace Elsa.Secrets.Management.Descriptors;

[Get("/secrets/descriptors")]
[RequirePermission(SecretsPermissions.Read)]
internal sealed class GetSecretDescriptorsEndpoint(ISecretTypeRegistry types, ISecretStoreRegistry stores, ISecretScopeRegistry scopes) : ApiEndpointWithoutRequest<SecretDescriptorsResponse>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "SecretsDescriptors";
    }

    public override Task<SecretDescriptorsResponse> HandleAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new SecretDescriptorsResponse
        {
            Types = types.List().ToArray(),
            Stores = stores.List().Select(store => store.Descriptor).ToArray(),
            Scopes = scopes.List().ToArray()
        });
}
