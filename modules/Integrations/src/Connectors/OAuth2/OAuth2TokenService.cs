using System.Globalization;
using System.Text;
using System.Text.Json;
using Duende.IdentityModel.Client;
using Elsa.Connections;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.OAuth;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Core.Resolution;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Stores;
using Microsoft.Extensions.Options;

namespace Elsa.Integrations.Connectors.OAuth2;

internal sealed class OAuth2TokenService(
    OAuth2Credentials credentials,
    ISecretStoreRegistry stores,
    IConnectionRepository connections,
    IHttpClientFactory httpClientFactory,
    IOptions<ConnectionsOptions> connectionsOptions,
    IOptions<WritableSecretStoreOptions> writableSecretStore,
    TimeProvider timeProvider)
{
    public static readonly TimeSpan ExpirySkew = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PkceLifetime = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions JsonOptions = new(Elsa.Serialization.Core.JsonBaseline.Options)
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public Uri CallbackUri
    {
        get
        {
            var origin = connectionsOptions.Value.PublicBaseUrl?.Trim().TrimEnd('/');
            if (string.IsNullOrWhiteSpace(origin) || !Uri.TryCreate(origin, UriKind.Absolute, out var baseUri))
                throw new InvalidOperationException("Elsa:Connections:PublicBaseUrl must be an absolute URL.");
            return new Uri(baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/_elsa/connections/oauth/callback");
        }
    }

    public async ValueTask<AuthorizationCodeRequest> BeginAuthorizationCodeAsync(
        IResolvedConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        EnsureGrantStoreWritable();
        var authorizationUrl = RequiredSetting(connection, OAuth2SettingKeys.AuthorizationUrl);
        var client = await ResolveClientAsync(connection, cancellationToken);
        var verifier = Pkce.CreateVerifier();
        var nonce = Pkce.CreateNonce();
        var state = EncodeState(connection.TenantId, connection.Name, nonce);
        await credentials.CreateAsync(connection, nonce, verifier, timeProvider.GetUtcNow().Add(PkceLifetime), cancellationToken);

        var challenge = Pkce.ChallengeS256(verifier);
        var url = new RequestUrl(authorizationUrl).CreateAuthorizeUrl(
            client.ClientId, "code", scope: connection.Settings.GetValueOrDefault(OAuth2SettingKeys.Scopes),
            redirectUri: CallbackUri.ToString(), state: state, codeChallenge: challenge, codeChallengeMethod: "S256");
        return new AuthorizationCodeRequest(url, state, challenge);
    }

    public async ValueTask<OAuth2Grant> CompleteAuthorizationCodeAsync(
        IResolvedConnection connection,
        string code,
        string state,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!TryParseState(state, out var tenantId, out var connectionName, out var nonce) ||
            !string.Equals(tenantId, connection.TenantId, StringComparison.Ordinal) ||
            !string.Equals(connectionName, connection.Name, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Unknown or expired authorization state.");
        }

        await EnsureCurrentAsync(connection, cancellationToken);
        var claimed = await credentials.ClaimAsync(connection, nonce, cancellationToken);
        var verifier = claimed.Value ?? throw new SecretNotFoundException();
        return await ExchangeAsync(connection,
            client => client.RequestAuthorizationCodeTokenAsync(code, CallbackUri.ToString(), verifier, cancellationToken: cancellationToken),
            claimed, previous: null, cancellationToken, browserReturn: true);
    }

    public async Task AbandonAsync(IResolvedConnection connection, string nonce, CancellationToken cancellationToken) =>
        await credentials.ClaimAsync(connection, nonce, cancellationToken);

    public async ValueTask<OAuth2Grant> GetValidGrantAsync(IResolvedConnection connection,
        bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await CurrentConnectionAsync(connection, cancellationToken);
        SecretExchange update;
        try
        {
            update = await credentials.OpenGrantAsync(connection, cancellationToken);
        }
        catch (SecretResolutionException exception) when (IsInteractive(connection) &&
            exception.FailureCode is SecretResolutionFailureCode.Revoked or SecretResolutionFailureCode.Expired or SecretResolutionFailureCode.Inactive)
        {
            throw await NeedsAuthorizationAsync(connection,
                $"Connection '{connection.Name}' needs authorization. Its grant is inactive.", cancellationToken);
        }

        var current = ReadGrant(connection, update);
        if (!forceRefresh && current is not null && IsUsable(current))
            return current;

        if (current?.RefreshToken is { Length: > 0 } refreshToken)
            return await ExchangeAsync(connection, client => client.RequestRefreshTokenAsync(refreshToken, cancellationToken: cancellationToken),
                update, current, cancellationToken);

        if (IsInteractive(connection))
            throw await NeedsAuthorizationAsync(connection,
                $"Connection '{connection.Name}' needs authorization. Its grant is missing, was issued for other settings, or expired without a refresh token.",
                cancellationToken);

        var scope = connection.Settings.GetValueOrDefault(OAuth2SettingKeys.Scopes);
        return await ExchangeAsync(connection, client => client.RequestClientCredentialsTokenAsync(scope, cancellationToken: cancellationToken),
            update, current, cancellationToken);
    }

    private bool IsUsable(OAuth2Grant grant) =>
        grant is { HasAccessToken: true } && (grant.ExpiresAt is null || grant.ExpiresAt.Value - ExpirySkew > timeProvider.GetUtcNow());

    /// <summary>The stored grant, or null when there is none or it was issued for something else than the connection now is.</summary>
    private static OAuth2Grant? ReadGrant(IResolvedConnection connection, SecretExchange update)
    {
        if (update.Value is null)
            return null;

        var grant = JsonSerializer.Deserialize<OAuth2Grant>(update.Value, JsonOptions);
        if (grant is null || update.Version is not { } version)
            throw new InvalidOperationException("The stored grant is invalid.");

        return grant.IssuedFor == OAuth2IssuedFor.Of(connection) ? grant with { Version = version } : null;
    }

    public static string EncodeState(string tenantId, string connectionName, string nonce)
    {
        var json = JsonSerializer.Serialize(new OAuth2StatePayload(tenantId, connectionName, nonce), JsonOptions);
        return Pkce.Base64Url(Encoding.UTF8.GetBytes(json));
    }

    public static bool TryParseState(string? state, out string tenantId, out string connectionName, out string nonce)
    {
        tenantId = "";
        connectionName = "";
        nonce = "";
        if (string.IsNullOrWhiteSpace(state) || !Pkce.TryBase64UrlDecode(state, out var bytes))
            return false;

        try
        {
            var payload = JsonSerializer.Deserialize<OAuth2StatePayload>(bytes, JsonOptions);
            if (payload is null ||
                string.IsNullOrWhiteSpace(payload.TenantId) ||
                string.IsNullOrWhiteSpace(payload.ConnectionName) ||
                string.IsNullOrWhiteSpace(payload.Nonce))
            {
                return false;
            }

            tenantId = payload.TenantId;
            connectionName = payload.ConnectionName;
            nonce = payload.Nonce;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal async ValueTask<OAuth2ClientCredentials> ResolveClientAsync(
        IResolvedConnection connection,
        CancellationToken cancellationToken)
    {
        var clientId = RequiredSetting(connection, OAuth2SettingKeys.ClientId);
        if (connection.DescribeCredential(OAuth2SecretFields.ClientSecret).Source is null)
            return new OAuth2ClientCredentials(clientId, null);

        var secret = await connection.GetSensitiveAsync(OAuth2SecretFields.ClientSecret, cancellationToken);
        return new OAuth2ClientCredentials(clientId, secret.IsEmpty ? null : secret.Reveal());
    }

    private void EnsureGrantStoreWritable() =>
        DefaultWritableSecretStore.GetRequiredWritable(stores, writableSecretStore.Value.DefaultWritableStoreName);

    private async ValueTask<OAuth2Grant> ExchangeAsync(
        IResolvedConnection connection,
        Func<TokenClient, Task<TokenResponse>> exchange,
        SecretExchange update,
        OAuth2Grant? previous,
        CancellationToken cancellationToken,
        bool browserReturn = false)
    {
        var issuedFor = OAuth2IssuedFor.Of(connection);
        var clientCredentials = await ResolveClientAsync(connection, cancellationToken);
        using var http = httpClientFactory.CreateClient(OAuth2HttpClientNames.HttpClientName);
        var client = new TokenClient(http, new TokenClientOptions
        {
            Address = RequiredSetting(connection, OAuth2SettingKeys.TokenUrl),
            ClientId = clientCredentials.ClientId,
            ClientSecret = clientCredentials.ClientSecret,
            ClientCredentialStyle = ClientCredentialStyle.PostBody
        });

        var response = await exchange(client);
        using var message = response.HttpResponse;
        cancellationToken.ThrowIfCancellationRequested();
        if (message is null)
            throw new InvalidOperationException("Token endpoint request failed.");
        // A browser return is bound to the exact revision that began sign-in. At runtime a
        // display edit or a competing status write must not discard a rotated refresh token.
        var current = await CurrentConnectionAsync(connection, cancellationToken);
        if (browserReturn && current.State.Version != connection.Version)
            throw Changed(connection);

        if (!message.IsSuccessStatusCode)
            return await HandleTokenFailureAsync(connection, previous, OAuth2TokenError.TryReadError(response.Raw),
                $"Token endpoint returned {(int)message.StatusCode}.", cancellationToken);

        if (response.Json is not { ValueKind: JsonValueKind.Object } root)
            throw new InvalidOperationException("Token endpoint returned an invalid response.");
        // Duende can stringify objects and numbers. Never persist those as credentials.
        if (root.TryGetProperty("access_token", out var access) && access.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)
            || root.TryGetProperty("refresh_token", out var refresh) && refresh.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            throw new InvalidOperationException("Token endpoint returned an invalid token type.");
        if (response.IsError || string.IsNullOrWhiteSpace(response.AccessToken))
            return await HandleTokenFailureAsync(connection, previous, OAuth2TokenError.ReadError(root),
                OAuth2TokenError.MissingAccessTokenMessage(root), cancellationToken);

        // Distinguish omitted expiry from an explicit zero, including string-valued lifetimes.
        DateTimeOffset? expiresAt = null;
        if (root.TryGetProperty("expires_in", out var expires) && TryReadExpiresIn(expires, out var seconds))
            expiresAt = timeProvider.GetUtcNow().AddSeconds(seconds);

        var grant = new OAuth2Grant
        {
            AccessToken = response.AccessToken!,
            RefreshToken = string.IsNullOrWhiteSpace(response.RefreshToken) ? previous?.RefreshToken : response.RefreshToken,
            ExpiresAt = expiresAt,
            TokenType = string.IsNullOrWhiteSpace(response.TokenType) ? previous?.TokenType ?? "Bearer" : response.TokenType,
            Scope = string.IsNullOrWhiteSpace(response.Scope) ? previous?.Scope : response.Scope,
            IssuedFor = issuedFor
        };

        OAuth2Grant written;
        try
        {
            var version = await update.CompleteAsync(JsonSerializer.Serialize(grant, JsonOptions), cancellationToken);
            written = grant with { Version = version };
        }
        catch (Exception exception) when (!browserReturn && exception is SecretNameInUseException or SecretVersionConflictException)
        {
            await CurrentConnectionAsync(connection, cancellationToken);
            return await ReadNewerGrantAsync(connection, update.Version, cancellationToken) ?? throw Changed(connection);
        }

        try
        {
            return await PublishGrantAsync(connection, written, browserReturn, cancellationToken);
        }
        catch (ConnectionConflictException)
        {
            // Deleting the connection may have missed a grant that was stored only now. Left behind, it would keep a new
            // connection with this name from storing its own.
            var latest = await connections.FindAsync(connection.TenantId, connection.Name, CancellationToken.None);
            if (latest?.Definition.IncarnationId != connection.IncarnationId)
                await update.DiscardAsync();
            throw;
        }
    }

    private async Task EnsureCurrentAsync(IResolvedConnection connection, CancellationToken cancellationToken)
    {
        if ((await CurrentConnectionAsync(connection, cancellationToken)).State.Version != connection.Version)
            throw Changed(connection);
    }

    private async Task<ConnectionDocument> CurrentConnectionAsync(IResolvedConnection connection, CancellationToken cancellationToken)
    {
        var latest = await connections.FindAsync(connection.TenantId, connection.Name, cancellationToken);
        if (latest is null || string.IsNullOrWhiteSpace(connection.IncarnationId) || connection.Version <= 0 ||
            latest.Definition.IncarnationId != connection.IncarnationId || latest.Definition.TenantId != connection.TenantId ||
            latest.Definition.Name != connection.Name || latest.Definition.AuthScheme != connection.AuthScheme ||
            latest.Definition.Owner != connection.Owner || latest.Definition.TypeName != connection.TypeName ||
            latest.State.Status is ConnectionStatuses.Revoked or ConnectionStatuses.Error ||
            latest.Definition.Settings.Count != connection.Settings.Count ||
            latest.Definition.Settings.Any(pair => !connection.Settings.TryGetValue(pair.Key, out var value) || pair.Value != value))
            throw Changed(connection);

        return latest;
    }

    private async Task<OAuth2Grant?> ReadNewerGrantAsync(IResolvedConnection connection, int? previousVersion,
        CancellationToken cancellationToken)
    {
        // A second worker may have committed the grant before publishing the new connection state.
        var current = ReadGrant(connection, await credentials.OpenGrantAsync(connection, cancellationToken));
        return current is not null && current.Version > (previousVersion ?? 0) && IsUsable(current) ? current : null;
    }

    private static ConnectionConflictException Changed(IResolvedConnection connection) =>
        new(connection.Name, "The connection changed while resolving its grant.");

    private static bool TryReadExpiresIn(JsonElement expires, out int seconds)
    {
        if (expires.ValueKind == JsonValueKind.Number && expires.TryGetInt32(out seconds))
            return true;
        if (expires.ValueKind == JsonValueKind.String
            && int.TryParse(expires.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds))
        {
            return true;
        }

        seconds = 0;
        return false;
    }

    private async Task<OAuth2Grant> HandleTokenFailureAsync(IResolvedConnection connection, OAuth2Grant? previous,
        string? error, string message, CancellationToken cancellationToken)
    {
        if (!IsInteractive(connection) || !OAuth2TokenError.IsPermanentGrantLoss(error))
            throw new InvalidOperationException(message);

        // A provider can reject an already consumed token after another worker has saved its replacement.
        if (previous is not null && await ReadNewerGrantAsync(connection, previous.Version, cancellationToken) is { } winner)
            return winner;

        throw await NeedsAuthorizationAsync(connection,
            $"Connection '{connection.Name}' needs authorization; the authorization server rejected its grant.",
            cancellationToken);
    }

    private static bool IsInteractive(IResolvedConnection connection)
    {
        var grantType = connection.Settings.GetValueOrDefault(OAuth2SettingKeys.GrantType) ?? OAuth2GrantTypes.ClientCredentials;
        return !string.Equals(grantType, OAuth2GrantTypes.ClientCredentials, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<ConnectionUnavailableException> NeedsAuthorizationAsync(
        IResolvedConnection connection,
        string message,
        CancellationToken cancellationToken)
    {
        var document = await CurrentConnectionAsync(connection, cancellationToken);
        if (document.State.Status != ConnectionStatuses.NeedsAuthorization)
        {
            if (document.State.Version != connection.Version)
                throw Changed(connection);

            document.State.Status = ConnectionStatuses.NeedsAuthorization;
            document.State.UpdatedAt = timeProvider.GetUtcNow();
            await connections.SaveAsync(document, cancellationToken);
        }

        return new ConnectionUnavailableException(connection.Name, ConnectionFaultCodes.Unavailable, message);
    }

    private async Task<OAuth2Grant> PublishGrantAsync(IResolvedConnection connection, OAuth2Grant written,
        bool browserReturn, CancellationToken cancellationToken)
    {
        const int maxAttempts = 8;
        var name = OAuth2SecretKeys.Grant(connection.Name);
        for (var attempt = 1; ; attempt++)
        {
            var document = await CurrentConnectionAsync(connection, cancellationToken);
            var state = document.State;
            if (state.Version != connection.Version)
            {
                if (browserReturn)
                    throw Changed(connection);

                // Recheck the stored grant before publishing over a concurrent status update.
                var current = ReadGrant(connection, await credentials.OpenGrantAsync(connection, cancellationToken));
                if (current != written)
                    return current is not null && current.Version > written.Version && IsUsable(current)
                        ? current
                        : throw Changed(connection);
            }

            if (state.Status == ConnectionStatuses.Ready && state.GrantSecretName == name && state.GrantSecretVersion == written.Version)
                return written;

            state.Status = ConnectionStatuses.Ready;
            state.GrantSecretName = name;
            state.GrantSecretVersion = written.Version;
            state.UpdatedAt = timeProvider.GetUtcNow();
            try
            {
                await connections.SaveAsync(document, cancellationToken);
                return written;
            }
            catch (ConnectionConflictException) when (!browserReturn && attempt < maxAttempts)
            {
                // Retry only the status update. The provider has already consumed the refresh token.
            }
        }
    }

    private static string RequiredSetting(IResolvedConnection connection, string key) =>
        connection.Settings.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Connection '{connection.Name}' is missing setting '{key}'.");
}

internal sealed record OAuth2ClientCredentials(string ClientId, string? ClientSecret);

internal sealed record AuthorizationCodeRequest(string AuthorizationUrl, string State, string Challenge);

internal sealed record OAuth2StatePayload(string TenantId, string ConnectionName, string Nonce);
