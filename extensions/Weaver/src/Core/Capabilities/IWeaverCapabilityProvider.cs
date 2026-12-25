
namespace Elsa.Weaver.Core.Capabilities;

public interface IWeaverCapabilityProvider
{
    ValueTask<IReadOnlyCollection<WeaverCapability>> GetCapabilitiesAsync(CancellationToken cancellationToken = default);
}
