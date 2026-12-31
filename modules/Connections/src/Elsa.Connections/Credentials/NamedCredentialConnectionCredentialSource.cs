using Elsa.Connections.Core;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.NamedCredentials;
using Elsa.Connections.NamedCredentials;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Elsa.Connections.Credentials;

/// <summary>
/// Resolves a connection field from a named credential (<c>Elsa:Credentials:&lt;name&gt;</c>) through
/// <see cref="IAccessTokenSourceRegistry"/>. The credential's <c>Kind</c> selects the source; hosts
/// add kinds without changing this type. The limits are checked again on every use, because the settings of the host can
/// change after the connection was saved.
/// </summary>
internal sealed class NamedCredentialConnectionCredentialSource(
    IAccessTokenSourceRegistry registry,
    NamedCredentialLimits limits,
    ILogger<NamedCredentialConnectionCredentialSource> logger,
    IConfiguration? configuration = null) : IConnectionCredentialSource
{
    public string Kind => ConnectionCredentialSourceKinds.NamedCredential;

    public void EnsureAllowed(ConnectionCredentialRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.NamedCredentialName))
            throw Refuse(request, $"Field '{request.FieldName}' has no named credential.");

        if (limits.Refusal(request.NamedCredentialName, request.TenantId, request.Destinations) is { } refusal)
            throw Refuse(request, refusal);
    }

    public async ValueTask<SensitiveValue> ResolveAsync(ConnectionCredentialRequest request, CancellationToken cancellationToken = default)
    {
        EnsureAllowed(request);
        var kind = configuration?[$"{NamedCredentialOptionKeys.SectionName}:{request.NamedCredentialName}:{NamedCredentialOptionKeys.Kind}"];
        if (string.IsNullOrWhiteSpace(kind))
            kind = ConfigurationAccessTokenSource.KindName;

        var source = registry.Find(kind) ?? throw Refuse(request, $"No named-credential source of kind '{kind}' is registered.");

        var token = await source.GetTokenAsync(
            new AccessTokenRequest(request.NamedCredentialName!, request.Audience),
            cancellationToken);
        return new SensitiveValue(token.Token);
    }

    // A workflow run reports only that its connection is unavailable, so the reason is logged here.
    private ConnectionUnavailableException Refuse(ConnectionCredentialRequest request, string reason)
    {
        logger.LogWarning("Connection {ConnectionName} got no credential. {Reason}", request.ConnectionName, reason);
        return new(request.ConnectionName, ConnectionFaultCodes.Unavailable, $"Connection '{request.ConnectionName}' got no credential. {reason}");
    }
}
