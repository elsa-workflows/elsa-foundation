using Elsa.Connections.Core.Types;

namespace Elsa.Connections.Types;

internal sealed class ConnectionTypeRegistry : IConnectionTypeRegistry
{
    private readonly IReadOnlyList<IConnectionTypeProvider> _providers;

    public ConnectionTypeRegistry(IEnumerable<IConnectionTypeProvider> providers)
    {
        var list = providers.ToArray();
        var duplicates = list
            .GroupBy(provider => provider.Descriptor.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        if (duplicates.Length > 0)
            throw new InvalidOperationException($"Duplicate connection type names: {string.Join(", ", duplicates)}.");
        _providers = list;
    }

    public IConnectionTypeProvider? Find(string name) =>
        _providers.FirstOrDefault(provider => string.Equals(provider.Descriptor.Name, name, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<IConnectionTypeProvider> List() => _providers;
}
