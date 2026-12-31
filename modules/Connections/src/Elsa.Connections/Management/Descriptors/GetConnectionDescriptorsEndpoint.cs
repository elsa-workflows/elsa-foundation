using Elsa.Connections.Core;
using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Types;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Connections.Management.Descriptors;

[Get("/connections/descriptors")]
[RequireAnyPermission(ConnectionsApi.WorkflowDesignRead, ConnectionsPermissions.Manage)]
internal sealed class GetConnectionDescriptorsEndpoint(IConnectionTypeRegistry types, IAuthenticationSchemeRegistry schemes) : ApiEndpointWithoutRequest<ConnectionDescriptorsResponse>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ConnectionsDescriptors";
    }

    public override Task<ConnectionDescriptorsResponse> HandleAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ConnectionDescriptorsResponse
        {
            Types = types.List().Select(provider => provider.Descriptor).ToArray(),
            Schemes = schemes.List().Select(provider => provider.Descriptor).ToArray()
        });
}
