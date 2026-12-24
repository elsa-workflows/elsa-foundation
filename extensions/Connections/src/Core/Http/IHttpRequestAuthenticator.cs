using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;

namespace Elsa.Connections.Core.Http;

/// <summary>
/// Applies a connection's credential to an outbound HTTP request. Must refuse to attach material
/// when <see cref="AllowedHostsPolicy.Allows"/> is false for the request URI.
/// </summary>
public interface IHttpRequestAuthenticator
{
    string SchemeName { get; }

    ValueTask ApplyAsync(HttpRequestMessage request, IResolvedConnection connection, CancellationToken cancellationToken = default);
}
