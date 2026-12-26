using Elsa.Connections.Core.Credentials;

namespace Elsa.Connections.Credentials;

internal sealed class ConnectionCredentialSourceRegistry : IConnectionCredentialSourceRegistry
{
    private readonly IReadOnlyDictionary<string, IConnectionCredentialSource> _sources;

    public ConnectionCredentialSourceRegistry(IEnumerable<IConnectionCredentialSource> sources)
    {
        var list = sources.ToArray();
        var duplicates = list
            .GroupBy(source => source.Kind, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        if (duplicates.Length > 0)
            throw new InvalidOperationException($"Duplicate connection credential source kinds: {string.Join(", ", duplicates)}.");
        _sources = list.ToDictionary(source => source.Kind, StringComparer.OrdinalIgnoreCase);
    }

    public IConnectionCredentialSource Get(string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        if (_sources.TryGetValue(kind, out var source))
            return source;

        throw new InvalidOperationException($"No connection credential source is registered for kind '{kind}'.");
    }
}
