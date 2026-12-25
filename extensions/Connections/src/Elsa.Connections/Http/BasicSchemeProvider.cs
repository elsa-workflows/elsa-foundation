using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Http;

namespace Elsa.Connections.Http;

internal sealed class BasicSchemeProvider : IAuthenticationSchemeProvider
{
    public AuthSchemeDescriptor Descriptor { get; } = new(
        HttpAuthSchemes.Basic,
        "Basic",
        [
            new AuthSchemeField(HttpConnectionSettingKeys.Username, "Username", Sensitive: false, "text"),
            new AuthSchemeField(HttpConnectionSecretFields.Password, "Password", Sensitive: true, "password")
        ],
        HasInteractiveAuthorization: false,
        HasRefreshableState: false,
        HasRevocation: false,
        RequiresWritableStore: false);
}
