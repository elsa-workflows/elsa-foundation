using Elsa.Connections.Core.AuthenticationSchemes;

namespace Elsa.Connections.AuthenticationSchemes;

internal sealed class AuthenticationSchemeRegistry(IEnumerable<IAuthenticationSchemeProvider> providers) : IAuthenticationSchemeRegistry
{
    private readonly IReadOnlyList<IAuthenticationSchemeProvider> _providers =
        ConnectionRegistrations.RequireUnique(providers, provider => provider.Descriptor.Name, "authentication scheme names");

    public IAuthenticationSchemeProvider? Find(string name) =>
        _providers.FirstOrDefault(provider => string.Equals(provider.Descriptor.Name, name, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<IAuthenticationSchemeProvider> List() => _providers;
}
