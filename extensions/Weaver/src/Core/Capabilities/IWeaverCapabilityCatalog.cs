
namespace Elsa.Weaver.Core.Capabilities;

public interface IWeaverCapabilityCatalog
{
    Task<IReadOnlyCollection<WeaverCapability>> ListAsync(CancellationToken cancellationToken = default);
}
