using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Http;

namespace Elsa.Connections.Http;

internal sealed class ApiKeySchemeProvider : IAuthenticationSchemeProvider
{
    public AuthSchemeDescriptor Descriptor { get; } = new(
        HttpAuthSchemes.ApiKey,
        "API key",
        [
            new AuthSchemeField(HttpConnectionSettingKeys.ApiKeyHeaderName, "Header name", Sensitive: false, "text", Required: false),
            new AuthSchemeField(HttpConnectionSettingKeys.ApiKeyPlacement, "Placement", Sensitive: false, "text", Required: false),
            new AuthSchemeField(HttpConnectionSettingKeys.ApiKeyQueryName, "Query name", Sensitive: false, "text", Required: false),
            new AuthSchemeField(HttpConnectionSecretFields.ApiKey, "API key", Sensitive: true, "password")
        ],
        HasInteractiveAuthorization: false,
        HasRefreshableState: false,
        HasRevocation: false,
        RequiresWritableStore: false);
}
