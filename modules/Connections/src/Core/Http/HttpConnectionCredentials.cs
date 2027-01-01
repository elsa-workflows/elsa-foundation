using Elsa.Connections.Core.Resolution;

namespace Elsa.Connections.Core.Http;

/// <summary>
/// Narrow public helper for first-party authenticators that attach credentials to an outbound request.
/// </summary>
public static class HttpConnectionCredentials
{
    public static void EnsureHostAllowed(HttpRequestMessage request, IResolvedConnection connection) =>
        HttpConnectionHostGuard.EnsureAllowed(request, connection);

    public static void SetAuthorization(HttpRequestMessage request, IResolvedConnection connection, string value) =>
        HttpConnectionHostGuard.SetAuthorization(request, connection, value);
}
