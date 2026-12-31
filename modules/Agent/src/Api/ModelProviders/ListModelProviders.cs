using Elsa.Agent.Connections;
using Elsa.Agent.Core.ModelClients;
using Elsa.Connections.Core.Types;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Agent.Api.ModelProviders;

[Get("/" + AgentApi.ModelProvidersRoute)]
[RequireAnyPermission(AgentApi.AuthorProvider, AgentApi.DesignManage, AgentSourcePermissions.Manage)]
internal sealed class ListModelProviders(IEnumerable<IConnectionTypeProvider> types, IEnumerable<IAgentModelCapabilitiesSource> sources) : ApiEndpointWithoutRequest<AgentModelProvidersResponse>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "AgentModelProviders";
        options.Accepts = ["*/*", "application/json"];
    }

    // Only a provider with both a connection type and exactly one capability owner can back an agent.
    public override Task<AgentModelProvidersResponse> HandleAsync(CancellationToken cancellationToken)
    {
        var owners = sources.GroupBy(x => x.ProviderKey, StringComparer.Ordinal).Where(x => x.Count() == 1).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        var items = types.OfType<AgentModelConnectionTypeProvider>()
            .Where(x => owners.Contains(x.ProviderKey))
            .GroupBy(x => x.ProviderKey, StringComparer.Ordinal).Where(x => x.Count() == 1).Select(x => x.Single())
            .Select(x => new AgentModelProviderView(x.ProviderKey, x.Descriptor.Name, x.Descriptor.DisplayName))
            .OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.ProviderKey, StringComparer.Ordinal)
            .ToArray();
        return Task.FromResult(new AgentModelProvidersResponse(items));
    }
}
