using Elsa.AI.Core.Providers;

namespace Elsa.AI.Providers;

internal sealed class DefaultAssistantProviderRegistry : IAssistantProviderRegistry
{
    public DefaultAssistantProviderRegistry(IEnumerable<IAssistantProvider> providers)
    {
        var registered = providers.ToList();
        if (registered.Count > 1)
            throw new AssistantHarnessConflictException(registered.Select(x => x.ProviderId).ToList());

        Active = registered.SingleOrDefault();
    }

    public IAssistantProvider? Active { get; }
}
