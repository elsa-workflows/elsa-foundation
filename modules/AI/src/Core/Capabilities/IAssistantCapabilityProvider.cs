
namespace Elsa.AI.Core.Capabilities;

public interface IAssistantCapabilityProvider
{
    ValueTask<IReadOnlyCollection<AssistantCapability>> GetCapabilitiesAsync(CancellationToken cancellationToken = default);
}
