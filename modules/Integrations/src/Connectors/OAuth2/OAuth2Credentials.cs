using Elsa.Connections.Core.OAuth;
using Elsa.Connections.Core.Resolution;
using Elsa.Secrets.Core.Management;

namespace Elsa.Integrations.Connectors.OAuth2;

/// <summary>Both ends use the same connection incarnation and revision. The return cannot select another destination.</summary>
internal sealed class OAuth2Credentials(ManagedSecrets credentials)
{
    public Task CreateAsync(IResolvedConnection connection, string nonce, string verifier, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
        credentials.BeginExchangeAsync(Field(connection, OAuth2SecretKeys.PkceField(nonce)), connection.Version, OAuthGrantFields.Grant, verifier, expiresAt, cancellationToken);

    public Task<SecretExchange> ClaimAsync(IResolvedConnection connection, string nonce, CancellationToken cancellationToken) =>
        credentials.ClaimExchangeAsync(Field(connection, OAuth2SecretKeys.PkceField(nonce)), connection.Version, OAuthGrantFields.Grant, cancellationToken);

    public Task<SecretExchange> OpenGrantAsync(IResolvedConnection connection, CancellationToken cancellationToken) =>
        credentials.OpenRuntimeFieldAsync(Field(connection, OAuthGrantFields.Grant), cancellationToken);

    private static ManagedSecretField Field(IResolvedConnection connection, string field)
    {
        if (string.IsNullOrWhiteSpace(connection.IncarnationId) || connection.Version <= 0)
            throw new InvalidOperationException("The connection has no creation identity or revision.");

        return new ManagedSecretField(connection.TenantId, connection.Name, connection.IncarnationId, field);
    }
}
