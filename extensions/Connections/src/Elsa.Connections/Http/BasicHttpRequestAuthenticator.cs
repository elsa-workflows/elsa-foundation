using System.Text;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Resolution;

namespace Elsa.Connections.Http;

internal sealed class BasicHttpRequestAuthenticator : IHttpRequestAuthenticator
{
    public string SchemeName => HttpAuthSchemes.Basic;

    public async ValueTask ApplyAsync(HttpRequestMessage request, IResolvedConnection connection, CancellationToken cancellationToken = default)
    {
        HttpConnectionHostGuard.EnsureAllowed(request, connection);
        var username = HttpConnectionHostGuard.ReadSetting(connection, HttpConnectionSettingKeys.Username, "");
        var password = await connection.GetSensitiveAsync(HttpConnectionSecretFields.Password, cancellationToken);
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password.Reveal()}"));
        HttpConnectionHostGuard.SetAuthorization(request, connection, $"Basic {token}");
    }
}
