using Elsa.Connections.Core.NamedCredentials;

namespace Elsa.Connections.NamedCredentials;

internal sealed class AccessTokenSourceRegistry : IAccessTokenSourceRegistry
{
    private readonly IReadOnlyList<IAccessTokenSource> _sources;

    public AccessTokenSourceRegistry(IEnumerable<IAccessTokenSource> sources)
    {
        var list = sources.ToArray();
        var duplicates = list
            .GroupBy(source => source.Kind, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        if (duplicates.Length > 0)
            throw new InvalidOperationException($"Duplicate access token source kinds: {string.Join(", ", duplicates)}.");
        _sources = list;
    }

    public IAccessTokenSource? Find(string kind) =>
        _sources.FirstOrDefault(source => string.Equals(source.Kind, kind, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<IAccessTokenSource> List() => _sources;
}
