using Elsa.Secrets.Core.Stores;

namespace Elsa.Secrets.Core.Types;

public sealed class SecretTypeRegistry(IEnumerable<ISecretTypeProvider> providers)
{
    private readonly IReadOnlyDictionary<string, ISecretTypeProvider> _providers = providers.ToDictionary(x => x.Descriptor.Name, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<SecretTypeDescriptor> List() => _providers.Values.Select(x => x.Descriptor).ToArray();

    /// <summary>Returns the registered provider for the requested secret type.</summary>
    /// <exception cref="SecretStoreConfigurationException">The type name has no registered provider.</exception>
    public ISecretTypeProvider Get(string name)
    {
        if (TryGet(name, out var provider))
            return provider!;

        throw new SecretStoreConfigurationException("Secret type not found.");
    }

    public bool TryGet(string name, out ISecretTypeProvider? provider) => _providers.TryGetValue(name, out provider);
}
