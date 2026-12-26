
namespace Elsa.AI.Core.Capabilities;

public interface IAssistantCapabilityCatalog
{
    Task<IReadOnlyCollection<AssistantCapability>> ListAsync(CancellationToken cancellationToken = default);
}
