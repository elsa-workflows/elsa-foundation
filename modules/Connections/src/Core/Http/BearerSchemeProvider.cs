using Elsa.Connections.Core.AuthenticationSchemes;

namespace Elsa.Connections.Core.Http;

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
