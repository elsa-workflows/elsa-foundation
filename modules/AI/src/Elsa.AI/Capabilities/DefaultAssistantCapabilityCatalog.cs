using Elsa.Events.Core.Contracts;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Contributions;

namespace Elsa.AI.Capabilities;

internal sealed class DefaultAssistantCapabilityCatalog(IInlineEventPublisher events) : IAssistantCapabilityCatalog
{
    public async Task<IReadOnlyCollection<AssistantCapability>> ListAsync(CancellationToken cancellationToken = default)
    {
        var collecting = new AssistantCapabilitiesCollecting();
        await events.Publish(collecting, cancellationToken);
        return collecting.Capabilities.OrderBy(x => x.Id, StringComparer.Ordinal).ToList();
    }
}
