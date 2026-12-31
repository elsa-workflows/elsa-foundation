using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Http;

namespace Elsa.Connections.Http;

internal sealed class BearerSchemeProvider : IAuthenticationSchemeProvider
{
    public AuthSchemeDescriptor Descriptor { get; } = new(
        HttpAuthSchemes.Bearer,
        "Bearer",
        [
            new AuthSchemeField(HttpConnectionSecretFields.Token, "Token", Sensitive: true, "password")
        ],
        HasInteractiveAuthorization: false,
        HasRefreshableState: false,
        HasRevocation: false,
        RequiresWritableStore: false);
}
