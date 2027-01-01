using Elsa.Connections.Core.Credentials;

namespace Elsa.Connections.Credentials;

internal sealed class ConnectionCredentialSourceRegistry(IEnumerable<IConnectionCredentialSource> sources) : IConnectionCredentialSourceRegistry
{
    private readonly IReadOnlyDictionary<string, IConnectionCredentialSource> _sources =
        ConnectionRegistrations.RequireUnique(sources, source => source.Kind, "connection credential source kinds")
            .ToDictionary(source => source.Kind, StringComparer.OrdinalIgnoreCase);

    public IConnectionCredentialSource Get(string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        if (_sources.TryGetValue(kind, out var source))
            return source;

        throw new InvalidOperationException($"No connection credential source is registered for kind '{kind}'.");
    }
}
