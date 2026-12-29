using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Resolution;

namespace Elsa.Connections.Http;

internal sealed class BearerHttpRequestAuthenticator : IHttpRequestAuthenticator
{
    public string SchemeName => HttpAuthSchemes.Bearer;

    public async ValueTask ApplyAsync(HttpRequestMessage request, IResolvedConnection connection, CancellationToken cancellationToken = default)
    {
        HttpConnectionHostGuard.EnsureAllowed(request, connection);
        var token = await connection.GetSensitiveAsync(HttpConnectionSecretFields.Token, cancellationToken);
        var value = token.Reveal();
        if (!value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            value = $"Bearer {value}";
        HttpConnectionHostGuard.SetAuthorization(request, connection, value);
    }
}
