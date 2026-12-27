using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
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
using Elsa.Secrets.Core.Types;
using Microsoft.Extensions.Options;

namespace Elsa.Integrations.Connectors.OAuth2;

internal sealed class OAuth2TokenService(
    ISecretValueResolver secrets,
    ISecretManager secretManager,
    ISecretStoreRegistry stores,
    IConnectionGrantWriter grants,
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
        await WriteNewAsync(
            connection.TenantId,
            OAuth2SecretKeys.Pkce(connection.Name, nonce),
            verifier,
            timeProvider.GetUtcNow().Add(PkceLifetime),
            cancellationToken);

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

        var pkceName = OAuth2SecretKeys.Pkce(connection.Name, nonce);
        var verifier = await ReadRawAsync(connection.TenantId, pkceName, cancellationToken)
            ?? throw new InvalidOperationException("Unknown or expired authorization state.");

        try
        {
            return await ExchangeAsync(connection,
                client => client.RequestAuthorizationCodeTokenAsync(code, CallbackUri.ToString(), verifier, cancellationToken: cancellationToken),
                expectedVersion: null, previous: null, cancellationToken);
        }
        finally
        {
            await DeletePkceAsync(connection.TenantId, connection.Name, nonce, cancellationToken);
        }
    }

    public ValueTask<bool> DeletePkceAsync(
        string tenantId,
        string connectionName,
        string nonce,
        CancellationToken cancellationToken = default) =>
        secretManager.DeleteAsync(tenantId, OAuth2SecretKeys.Pkce(connectionName, nonce), cancellationToken);

    public async ValueTask<OAuth2Grant> GetValidGrantAsync(IResolvedConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var current = await ReadGrantAsync(connection, cancellationToken);
        if (current is { HasAccessToken: true } && !IsExpired(current))
            return current;

        return await RefreshAsync(connection, current, cancellationToken);
    }

    /// <summary>
    /// Refreshes an expired or rejected grant. A 401 retry with no refresh token (authorization-code)
    /// faults: the connection needs authorization again. Pass <paramref name="forceRefresh"/> on
    /// that retry so this method reads the stored grant once instead of the caller reading it first.
    /// </summary>
    public async ValueTask<OAuth2Grant> RefreshAsync(
        IResolvedConnection connection,
        OAuth2Grant? current,
        CancellationToken cancellationToken = default,
        bool forceRefresh = false)
    {
        ArgumentNullException.ThrowIfNull(connection);
        OAuth2Grant? latest;
        if (forceRefresh)
        {
            latest = current ?? await ReadGrantAsync(connection, cancellationToken);
        }
        else
        {
            latest = await ReadGrantAsync(connection, cancellationToken);
            if (latest is { HasAccessToken: true } && !IsExpired(latest) && latest.Version != current?.Version)
                return latest;

            latest ??= current;
        }

        if (latest?.RefreshToken is { Length: > 0 })
        {
            return await ExchangeAsync(connection,
                client => client.RequestRefreshTokenAsync(latest.RefreshToken, cancellationToken: cancellationToken),
                latest.Version, latest, cancellationToken);
        }

        var grantType = connection.Settings.GetValueOrDefault(OAuth2SettingKeys.GrantType) ?? OAuth2GrantTypes.ClientCredentials;
        if (!string.Equals(grantType, OAuth2GrantTypes.ClientCredentials, StringComparison.OrdinalIgnoreCase))
        {
            await FailNeedsAuthorizationAsync(
                connection,
                $"Connection '{connection.Name}' needs authorization; its grant is missing or expired and has no refresh token.",
                cancellationToken);
        }

        return await AcquireClientCredentialsAsync(connection, latest?.Version, latest, cancellationToken);
    }

    public ValueTask<OAuth2Grant> AcquireClientCredentialsAsync(
        IResolvedConnection connection,
        int? expectedVersion = null,
        CancellationToken cancellationToken = default) =>
        AcquireClientCredentialsAsync(connection, expectedVersion, previous: null, cancellationToken);

    private ValueTask<OAuth2Grant> AcquireClientCredentialsAsync(
        IResolvedConnection connection,
        int? expectedVersion,
        OAuth2Grant? previous,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var scope = connection.Settings.GetValueOrDefault(OAuth2SettingKeys.Scopes);
        return ExchangeAsync(connection,
            client => client.RequestClientCredentialsTokenAsync(scope, cancellationToken: cancellationToken),
            expectedVersion, previous, cancellationToken);
    }

    public bool IsExpired(OAuth2Grant grant)
    {
        if (grant.ExpiresAt is null)
            return false;
        return grant.ExpiresAt.Value - ExpirySkew <= timeProvider.GetUtcNow();
    }

    public async ValueTask<OAuth2Grant?> ReadGrantAsync(IResolvedConnection connection, CancellationToken cancellationToken)
    {
        var name = OAuth2SecretKeys.Grant(connection.Name);
        var resolved = await secrets.ResolveAsync(connection.TenantId, new SecretReference(name), cancellationToken);
        if (!resolved.Succeeded || string.IsNullOrWhiteSpace(resolved.Value))
            return null;

        var grant = JsonSerializer.Deserialize<OAuth2Grant>(resolved.Value, JsonOptions);
        if (grant is null)
            return null;

        var meta = await secretManager.FindAsync(connection.TenantId, name, cancellationToken);
        return grant with { Version = meta?.CurrentVersion ?? grant.Version };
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
        try
        {
            var secret = await connection.GetSensitiveAsync(OAuth2SecretFields.ClientSecret, cancellationToken);
            return new OAuth2ClientCredentials(clientId, secret.IsEmpty ? null : secret.Reveal());
        }
        catch (ConnectionUnavailableException)
        {
            return new OAuth2ClientCredentials(clientId, null);
        }
    }

    private string GrantStoreName =>
        DefaultWritableSecretStore.ResolveName(writableSecretStore.Value.DefaultWritableStoreName);

    private void EnsureGrantStoreWritable() =>
        DefaultWritableSecretStore.GetRequiredWritable(stores, writableSecretStore.Value.DefaultWritableStoreName);

    private async ValueTask<OAuth2Grant> ExchangeAsync(
        IResolvedConnection connection,
        Func<TokenClient, Task<TokenResponse>> exchange,
        int? expectedVersion,
        OAuth2Grant? previous,
        CancellationToken cancellationToken)
    {
        var credentials = await ResolveClientAsync(connection, cancellationToken);
        using var http = httpClientFactory.CreateClient(OAuth2HttpClientNames.HttpClientName);
        var client = new TokenClient(http, new TokenClientOptions
        {
            Address = RequiredSetting(connection, OAuth2SettingKeys.TokenUrl),
            ClientId = credentials.ClientId,
            ClientSecret = credentials.ClientSecret,
            ClientCredentialStyle = ClientCredentialStyle.PostBody
        });

        var response = await exchange(client);
        using var message = response.HttpResponse;
        cancellationToken.ThrowIfCancellationRequested();
        if (message is null)
            throw new InvalidOperationException("Token endpoint request failed.");
        if (!message.IsSuccessStatusCode)
            await ThrowForTokenEndpointFailureAsync(connection, message.StatusCode, response.Raw ?? "", cancellationToken);

        if (response.Json is not { ValueKind: JsonValueKind.Object } root)
            throw new InvalidOperationException("Token endpoint returned an invalid response.");
        // Duende can stringify objects and numbers. Never persist those as credentials.
        if (root.TryGetProperty("access_token", out var access) && access.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)
            || root.TryGetProperty("refresh_token", out var refresh) && refresh.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            throw new InvalidOperationException("Token endpoint returned an invalid token type.");
        if (response.IsError || string.IsNullOrWhiteSpace(response.AccessToken))
            await ThrowForMissingAccessTokenAsync(connection, root, cancellationToken);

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
            Scope = string.IsNullOrWhiteSpace(response.Scope) ? previous?.Scope : response.Scope
        };

        var written = await WriteGrantAsync(connection, grant, expectedVersion, cancellationToken);
        await MarkReadyAsync(connection, OAuth2SecretKeys.Grant(connection.Name), written.Version, cancellationToken);
        return written;
    }

    private async ValueTask<OAuth2Grant> WriteGrantAsync(
        IResolvedConnection connection,
        OAuth2Grant grant,
        int? expectedVersion,
        CancellationToken cancellationToken)
    {
        var name = OAuth2SecretKeys.Grant(connection.Name);
        var current = await secretManager.FindAsync(connection.TenantId, name, cancellationToken);
        if (current is null)
        {
            try
            {
                var created = await secretManager.CreateAsync(connection.TenantId, new CreateSecretRequest
                {
                    Name = name,
                    Value = SerializeGrant(grant),
                    TypeName = SecretTypeNames.Text,
                    StoreName = GrantStoreName
                }, cancellationToken);
                return grant with { Version = created.CurrentVersion ?? 1 };
            }
            catch (SecretNameInUseException)
            {
                var winner = await ReadGrantAsync(connection, cancellationToken);
                if (winner is not null)
                    return winner;
                throw;
            }
        }

        var cas = await grants.TryCompareAndSwapAsync(new GrantWriteRequest
        {
            TenantId = connection.TenantId,
            ConnectionName = connection.Name,
            GrantSecretName = name,
            ExpectedSecretVersion = expectedVersion ?? current.CurrentVersion ?? 0,
            AccessToken = grant.AccessToken,
            RefreshToken = grant.RefreshToken,
            ExpiresAt = grant.ExpiresAt,
            TokenType = grant.TokenType,
            Scope = grant.Scope
        }, cancellationToken);

        if (cas.Status == GrantWriteStatus.Written)
            return grant with { Version = cas.CurrentVersion ?? (grant.Version + 1) };

        var existing = await ReadGrantAsync(connection, cancellationToken);
        if (existing is not null)
            return existing;
        throw new InvalidOperationException("Grant compare-and-swap lost and no grant could be re-read.");
    }

    private async ValueTask WriteNewAsync(
        string tenantId,
        string name,
        string value,
        DateTimeOffset? expiresAt,
        CancellationToken cancellationToken)
    {
        await secretManager.CreateAsync(tenantId, new CreateSecretRequest
        {
            Name = name,
            Value = value,
            TypeName = SecretTypeNames.Text,
            StoreName = GrantStoreName,
            ExpiresAt = expiresAt
        }, cancellationToken);
    }

    private async ValueTask<string?> ReadRawAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        var resolved = await secrets.ResolveAsync(tenantId, new SecretReference(name), cancellationToken);
        return resolved.Succeeded ? resolved.Value : null;
    }

    private static string SerializeGrant(OAuth2Grant grant) => JsonSerializer.Serialize(new Dictionary<string, string?>
    {
        ["access_token"] = grant.AccessToken,
        ["refresh_token"] = grant.RefreshToken,
        ["expires_at"] = grant.ExpiresAt?.ToString("O"),
        ["token_type"] = grant.TokenType,
        ["scope"] = grant.Scope
    });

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

    [DoesNotReturn]
    private async ValueTask ThrowForTokenEndpointFailureAsync(
        IResolvedConnection connection,
        HttpStatusCode statusCode,
        string body,
        CancellationToken cancellationToken)
    {
        var error = OAuth2TokenError.TryReadError(body);
        if (IsInteractive(connection) && OAuth2TokenError.IsPermanentGrantLoss(error))
        {
            await FailNeedsAuthorizationAsync(
                connection,
                $"Connection '{connection.Name}' needs authorization; the authorization server rejected its grant.",
                cancellationToken);
        }

        throw new InvalidOperationException($"Token endpoint returned {(int)statusCode}.");
    }

    [DoesNotReturn]
    private async ValueTask ThrowForMissingAccessTokenAsync(
        IResolvedConnection connection,
        JsonElement root,
        CancellationToken cancellationToken)
    {
        var error = OAuth2TokenError.ReadError(root);
        if (IsInteractive(connection) && OAuth2TokenError.IsPermanentGrantLoss(error))
        {
            await FailNeedsAuthorizationAsync(
                connection,
                $"Connection '{connection.Name}' needs authorization; the authorization server rejected its grant.",
                cancellationToken);
        }

        throw new InvalidOperationException(OAuth2TokenError.MissingAccessTokenMessage(root));
    }

    private static bool IsInteractive(IResolvedConnection connection)
    {
        var grantType = connection.Settings.GetValueOrDefault(OAuth2SettingKeys.GrantType) ?? OAuth2GrantTypes.ClientCredentials;
        return !string.Equals(grantType, OAuth2GrantTypes.ClientCredentials, StringComparison.OrdinalIgnoreCase);
    }

    [DoesNotReturn]
    private async ValueTask FailNeedsAuthorizationAsync(
        IResolvedConnection connection,
        string message,
        CancellationToken cancellationToken)
    {
        await TrySetStatusAsync(
            connection,
            ConnectionStatuses.NeedsAuthorization,
            grantSecretName: null,
            grantSecretVersion: null,
            writeGrant: false,
            cancellationToken);
        throw new ConnectionUnavailableException(connection.Name, ConnectionFaultCodes.Unavailable, message);
    }

    private ValueTask MarkReadyAsync(
        IResolvedConnection connection,
        string grantSecretName,
        int grantSecretVersion,
        CancellationToken cancellationToken) =>
        TrySetStatusAsync(
            connection,
            ConnectionStatuses.Ready,
            grantSecretName,
            grantSecretVersion,
            writeGrant: true,
            cancellationToken);

    private async ValueTask TrySetStatusAsync(
        IResolvedConnection connection,
        string status,
        string? grantSecretName,
        int? grantSecretVersion,
        bool writeGrant,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var document = await connections.FindAsync(connection.TenantId, connection.Name, cancellationToken);
            if (document is null)
            {
                throw new ConnectionUnavailableException(
                    connection.Name,
                    ConnectionFaultCodes.Unavailable,
                    $"Connection '{connection.Name}' was not found in this tenant.");
            }

            if (string.Equals(document.State.Status, ConnectionStatuses.Revoked, StringComparison.Ordinal))
                return;

            var sameStatus = string.Equals(document.State.Status, status, StringComparison.Ordinal);
            var sameGrant = !writeGrant ||
                (string.Equals(document.State.GrantSecretName, grantSecretName, StringComparison.Ordinal) &&
                 document.State.GrantSecretVersion == grantSecretVersion);
            if (sameStatus && sameGrant)
                return;

            document.State.Status = status;
            if (writeGrant)
            {
                document.State.GrantSecretName = grantSecretName;
                document.State.GrantSecretVersion = grantSecretVersion;
            }

            document.State.UpdatedAt = timeProvider.GetUtcNow();
            try
            {
                await connections.SaveAsync(document, cancellationToken);
                return;
            }
            catch (ConnectionConflictException) when (attempt < 7)
            {
                // Another writer won the compare-and-swap; re-read and try again.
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
