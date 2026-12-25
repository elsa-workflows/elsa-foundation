using Elsa.Weaver.Core.Providers;

namespace Elsa.Weaver.Providers;

internal sealed class DefaultWeaverProviderRegistry : IWeaverProviderRegistry
{
    public DefaultWeaverProviderRegistry(IEnumerable<IWeaverProvider> providers)
    {
        var registered = providers.ToList();
        if (registered.Count > 1)
            throw new WeaverHarnessConflictException(registered.Select(x => x.ProviderId).ToList());

        Active = registered.SingleOrDefault();
    }

    public IWeaverProvider? Active { get; }
}
