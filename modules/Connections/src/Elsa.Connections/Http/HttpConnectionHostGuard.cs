using Elsa.Connections.Core;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Resolution;

namespace Elsa.Connections.Http;

internal static class HttpConnectionHostGuard
{
    public static string ReadSetting(IResolvedConnection connection, string key, string fallback) =>
        connection.Settings.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;

    public static bool AllowsInsecureHttp(IReadOnlyDictionary<string, string> settings) =>
        settings.TryGetValue(HttpConnectionSettingKeys.AllowInsecureHttp, out var flag) &&
        bool.TryParse(flag, out var allowed) &&
        allowed;

    public static void EnsureAllowed(HttpRequestMessage request, IResolvedConnection connection)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("The HTTP request has no URI.");
        if (!connection.Hosts.Allows(uri))
        {
            throw new ConnectionUnavailableException(
                connection.Name,
                ConnectionFaultCodes.HostNotAllowed,
                $"Connection '{connection.Name}' refuses to attach credentials to host '{uri.IdnHost}'.");
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !AllowsInsecureHttp(connection.Settings))
        {
            throw new ConnectionUnavailableException(
                connection.Name,
                ConnectionFaultCodes.InsecureHttp,
                $"Connection '{connection.Name}' requires HTTPS before applying credentials.");
        }
    }

    public static HttpConnectionApplication MarkApplied(HttpRequestMessage request, IResolvedConnection connection)
    {
        if (!request.Options.TryGetValue(HttpConnectionRequestOptionKeys.Applied, out var applied) || applied is null)
        {
            applied = new HttpConnectionApplication
            {
                ConnectionName = connection.Name,
                Hosts = connection.Hosts,
                AllowInsecureHttp = AllowsInsecureHttp(connection.Settings)
            };
            request.Options.Set(HttpConnectionRequestOptionKeys.Applied, applied);
        }

        return applied;
    }

    public static void SetAuthorization(HttpRequestMessage request, IResolvedConnection connection, string value)
    {
        if (value.AsSpan().IndexOfAny('\r', '\n') >= 0)
            throw new InvalidOperationException("A connection credential contains a carriage return or a line feed, which a header value cannot hold.");

        request.Headers.Remove("Authorization");
        request.Headers.TryAddWithoutValidation("Authorization", value);
        MarkApplied(request, connection).HeaderNames.Add("Authorization");
    }

    public static void SetHeader(HttpRequestMessage request, IResolvedConnection connection, string headerName, string value)
    {
        if (value.AsSpan().IndexOfAny('\r', '\n') >= 0)
            throw new InvalidOperationException("A connection credential contains a carriage return or a line feed, which a header value cannot hold.");

        request.Headers.Remove(headerName);
        request.Headers.TryAddWithoutValidation(headerName, value);
        MarkApplied(request, connection).HeaderNames.Add(headerName);
    }
}
