using Elsa.Connections.Core.AuthenticationSchemes;

namespace Elsa.Connections.AuthenticationSchemes;

internal sealed class AuthenticationSchemeRegistry : IAuthenticationSchemeRegistry
{
    private readonly IReadOnlyList<IAuthenticationSchemeProvider> _providers;

    public AuthenticationSchemeRegistry(IEnumerable<IAuthenticationSchemeProvider> providers)
    {
        var list = providers.ToArray();
        var duplicates = list
            .GroupBy(provider => provider.Descriptor.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        if (duplicates.Length > 0)
            throw new InvalidOperationException($"Duplicate authentication scheme names: {string.Join(", ", duplicates)}.");
        _providers = list;
    }

    public IAuthenticationSchemeProvider? Find(string name) =>
        _providers.FirstOrDefault(provider => string.Equals(provider.Descriptor.Name, name, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<IAuthenticationSchemeProvider> List() => _providers;
}
