namespace Elsa.Connections.Core;

public sealed class ConnectionsOptions
{
    public const string SectionName = "Elsa:Connections";
    public const string OAuthCallbackPath = "/_elsa/connections/oauth/callback";

    /// <summary>Public base URL of the server, including any deployment path.</summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>
    /// The exact redirect URI to register with the provider and send in both OAuth requests.
    /// Requires an absolute HTTP or HTTPS URL with a host and no user information. Otherwise returns null.
    /// </summary>
    public string? GetOAuthRedirectUri()
    {
        if (!Uri.TryCreate(PublicBaseUrl?.Trim(), UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp) ||
            baseUri.Host.Length == 0)
            return null;

        // UserInfo is empty for both "https://host" and "https://@host".
        if (baseUri.GetLeftPart(UriPartial.Authority).Contains('@'))
            return null;

        var prefix = baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return prefix + OAuthCallbackPath;
    }
}
