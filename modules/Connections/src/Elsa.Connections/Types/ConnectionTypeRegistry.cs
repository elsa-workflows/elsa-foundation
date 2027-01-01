using Elsa.Connections.Core.Types;

namespace Elsa.Connections.Types;

internal sealed class ConnectionTypeRegistry(IEnumerable<IConnectionTypeProvider> providers) : IConnectionTypeRegistry
{
    private readonly IReadOnlyList<IConnectionTypeProvider> _providers =
        ConnectionRegistrations.RequireUnique(providers, provider => provider.Descriptor.Name, "connection type names");

    public IConnectionTypeProvider? Find(string name) =>
        _providers.FirstOrDefault(provider => string.Equals(provider.Descriptor.Name, name, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<IConnectionTypeProvider> List() => _providers;
}
