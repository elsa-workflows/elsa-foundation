using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Resolution;

namespace Elsa.Connections.Http;

internal sealed class ApiKeyHttpRequestAuthenticator : IHttpRequestAuthenticator
{
    public string SchemeName => HttpAuthSchemes.ApiKey;

    public async ValueTask ApplyAsync(HttpRequestMessage request, IResolvedConnection connection, CancellationToken cancellationToken = default)
    {
        HttpConnectionHostGuard.EnsureAllowed(request, connection);
        var key = await connection.GetSensitiveAsync(HttpConnectionSecretFields.ApiKey, cancellationToken);
        var placement = HttpConnectionHostGuard.ReadSetting(connection, HttpConnectionSettingKeys.ApiKeyPlacement, ApiKeyPlacements.Header);

        if (string.Equals(placement, ApiKeyPlacements.Query, StringComparison.OrdinalIgnoreCase))
        {
            var queryName = HttpConnectionHostGuard.ReadSetting(connection, HttpConnectionSettingKeys.ApiKeyQueryName, "api_key");
            var uri = request.RequestUri ?? throw new InvalidOperationException("The HTTP request has no URI.");
            var builder = new UriBuilder(uri);
            var separator = string.IsNullOrEmpty(builder.Query) ? "" : "&";
            builder.Query = builder.Query.TrimStart('?') + separator + Uri.EscapeDataString(queryName) + "=" + Uri.EscapeDataString(key.Reveal());
            request.RequestUri = builder.Uri;
            var applied = HttpConnectionHostGuard.MarkApplied(request, connection);
            applied.QueryNames.Add(queryName);
            return;
        }

        var headerName = HttpConnectionHostGuard.ReadSetting(connection, HttpConnectionSettingKeys.ApiKeyHeaderName, "Authorization");
        if (string.Equals(headerName, "Authorization", StringComparison.OrdinalIgnoreCase))
        {
            HttpConnectionHostGuard.SetAuthorization(request, connection, key.Reveal());
            return;
        }

        HttpConnectionHostGuard.SetHeader(request, connection, headerName, key.Reveal());
    }
}
