using Elsa.Events.Core.Contracts;
using Elsa.Weaver.Core.Capabilities;
using Elsa.Weaver.Core.Contributions;

namespace Elsa.Weaver.Capabilities;

internal sealed class DefaultWeaverCapabilityCatalog(IInlineEventPublisher events) : IWeaverCapabilityCatalog
{
    public async Task<IReadOnlyCollection<WeaverCapability>> ListAsync(CancellationToken cancellationToken = default)
    {
        var collecting = new WeaverCapabilitiesCollecting();
        await events.Publish(collecting, cancellationToken);
        return collecting.Capabilities.OrderBy(x => x.Id, StringComparer.Ordinal).ToList();
    }
}
