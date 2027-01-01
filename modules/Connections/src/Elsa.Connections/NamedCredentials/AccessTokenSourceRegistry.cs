using Elsa.Connections.Core.NamedCredentials;

namespace Elsa.Connections.NamedCredentials;

internal sealed class AccessTokenSourceRegistry(IEnumerable<IAccessTokenSource> sources) : IAccessTokenSourceRegistry
{
    private readonly IReadOnlyList<IAccessTokenSource> _sources =
        ConnectionRegistrations.RequireUnique(sources, source => source.Kind, "access token source kinds");

    public IAccessTokenSource? Find(string kind) =>
        _sources.FirstOrDefault(source => string.Equals(source.Kind, kind, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<IAccessTokenSource> List() => _sources;
}
