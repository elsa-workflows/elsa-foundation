using Elsa.Connections.Core.Resolution;

namespace Elsa.Integrations.Connectors.OAuth2;

/// <summary>
/// What a stored grant was issued for. The connection may change afterwards, and then its grant must not be used:
/// someone could send it to another host.
/// </summary>
internal sealed record OAuth2IssuedFor(string GrantType, string ClientId, string TokenUrl, string Scopes, string ClientSecret, string Requests)
{
    /// <summary>Refuses a connection whose client secret the settings of the host no longer allow.</summary>
    public static OAuth2IssuedFor Of(IResolvedConnection connection)
    {
        var (source, requests) = connection.DescribeCredential(OAuth2SecretFields.ClientSecret);
        var hosts = requests.Hosts.Hosts.Select(host => host.Trim().ToLowerInvariant());
        // Another port can be another service, so the endpoints count by origin and not only by host.
        var origins = requests.Endpoints.Select(endpoint => endpoint.GetLeftPart(UriPartial.Authority));
        return new(
            Setting(OAuth2SettingKeys.GrantType).ToLowerInvariant(),
            Setting(OAuth2SettingKeys.ClientId),
            Setting(OAuth2SettingKeys.TokenUrl),
            Setting(OAuth2SettingKeys.Scopes),
            source ?? "",
            string.Join(' ', [
                requests.Hosts.Kind,
                requests.AllowInsecureHttp ? "http" : "https",
                ..hosts.Concat(origins).Distinct().Order(StringComparer.Ordinal)
            ]));

        string Setting(string key) => connection.Settings.GetValueOrDefault(key)?.Trim() ?? "";
    }
}
