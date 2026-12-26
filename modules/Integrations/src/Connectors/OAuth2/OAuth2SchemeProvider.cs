using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Http;
using Elsa.Secrets.Core.Stores;
using Microsoft.Extensions.Options;

namespace Elsa.Integrations.Connectors.OAuth2;

internal sealed class OAuth2SchemeProvider(
    ISecretStoreRegistry stores,
    IOptions<WritableSecretStoreOptions> writableSecretStore) : IAuthenticationSchemeProvider
{
    public AuthSchemeDescriptor Descriptor { get; } = new(
        HttpAuthSchemes.OAuth2,
        "OAuth 2.0",
        [
            new AuthSchemeField(OAuth2SettingKeys.GrantType, "Grant type", Sensitive: false, "text"),
            new AuthSchemeField(OAuth2SettingKeys.TokenUrl, "Token URL", Sensitive: false, "url"),
            new AuthSchemeField(OAuth2SettingKeys.AuthorizationUrl, "Authorization URL", Sensitive: false, "url", Required: false),
            new AuthSchemeField(OAuth2SettingKeys.ScopesUrl, "Scopes URL", Sensitive: false, "url", Required: false),
            new AuthSchemeField(OAuth2SettingKeys.Scopes, "Scopes", Sensitive: false, "text", Required: false),
            new AuthSchemeField(OAuth2SettingKeys.ClientId, "Client ID", Sensitive: false, "text"),
            new AuthSchemeField(OAuth2SecretFields.ClientSecret, "Client secret", Sensitive: true, "password", Required: false),
            new AuthSchemeField(OAuth2SettingKeys.TokenHeaderScheme, "Token header scheme", Sensitive: false, "text", Required: false)
        ],
        HasInteractiveAuthorization: true,
        HasRefreshableState: true,
        HasRevocation: false,
        RequiresWritableStore: true);

    public ValueTask ValidateAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        _ = tenantId;
        _ = cancellationToken;
        DefaultWritableSecretStore.GetRequiredWritable(stores, writableSecretStore.Value.DefaultWritableStoreName);
        return ValueTask.CompletedTask;
    }
}
