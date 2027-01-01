using Elsa.Connections.Core;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Management;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Resolution;

namespace Elsa.Connections.Credentials;

internal sealed class SecretConnectionCredentialSource(ISecretValueResolver secretValueResolver) : IConnectionCredentialSource
{
    public string Kind => ConnectionCredentialSourceKinds.Secret;

    public async ValueTask<SensitiveValue> ResolveAsync(ConnectionCredentialRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SecretName))
        {
            throw new ConnectionUnavailableException(
                request.ConnectionName,
                ConnectionFaultCodes.Unavailable,
                $"Connection '{request.ConnectionName}' field '{request.FieldName}' has no secret reference.");
        }

        // A save refuses this too, but the reference can be older than that check.
        if (ConnectionSecrets.IsGrant(request.SecretName))
        {
            throw new ConnectionUnavailableException(
                request.ConnectionName,
                ConnectionFaultCodes.Unavailable,
                $"Connection '{request.ConnectionName}' field '{request.FieldName}' refers to the tokens of a connection, which cannot be used as a credential.");
        }

        ResolvedSecret resolved;
        try
        {
            resolved = request.ExpectedSecretOwnerId is { } expectedOwnerId
                ? await secretValueResolver.ResolveOwnedAsync(request.TenantId, request.SecretName, expectedOwnerId, cancellationToken)
                : await secretValueResolver.ResolveAsync(request.TenantId, new SecretReference(request.SecretName), cancellationToken);
        }
        catch (Exception exception) when (StoreFaults.IsStoreFault(exception))
        {
            throw StoreFaults.Failed(request.ConnectionName, exception);
        }

        if (!resolved.Succeeded || resolved.Value is null ||
            request.ExpectedSecretOwnerId is { } ownerId && resolved.Metadata?.OwnerId != ownerId)
        {
            throw new ConnectionUnavailableException(
                request.ConnectionName,
                ConnectionFaultCodes.Unavailable,
                $"Connection '{request.ConnectionName}' could not resolve secret field '{request.FieldName}'.");
        }

        return new SensitiveValue(resolved.Value);
    }
}
