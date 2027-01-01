using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;

namespace Elsa.Secrets.Core.Management.Rotate;

internal sealed class RotateSecret(
    SecretEditor editor,
    ISecretNameValidator nameValidator,
    ISecretStoreRegistry storeRegistry,
    SecretTypeRegistry typeRegistry,
    TimeProvider timeProvider)
{
    public async Task<SecretMetadata> HandleAsync(string tenantId, string name, RotateSecretRequest request, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        var gate = await SecretRotationGate.EnterAsync(tenantId, nameValidator.Normalize(name), cancellationToken);
        try
        {
            var rotated = await editor.EditAsync(
                tenantId,
                name,
                "rotate",
                record => AddVersionAsync(record, request, cancellationToken),
                cancellationToken,
                // The secret was at the expected version when it was loaded, so losing the save means it no longer is.
                lostSave: request.ExpectedVersion is { } expected ? secret => new SecretVersionConflictException(secret.Name, expected) : null);
            return rotated.ToMetadata(timeProvider.GetUtcNow());
        }
        finally
        {
            gate.Exit();
        }
    }

    private async Task AddVersionAsync(SecretRevisionedRecord record, RotateSecretRequest request, CancellationToken cancellationToken)
    {
        var secret = record.Secret;
        if (request.ExpectedOwnerId is not null && request.ExpectedOwnerId != secret.OwnerId ||
            request.ExpectedSecretId is not null && request.ExpectedSecretId != secret.Id)
            throw new SecretNameInUseException(secret.Name);

        if (request.ExpectedRevision is not null && request.ExpectedRevision != record.Revision)
            throw new SecretChangedException();

        var now = timeProvider.GetUtcNow();
        var currentVersion = secret.GetLatestActiveVersion(now)?.Version;
        if (request.ExpectedVersion is { } expected && currentVersion != expected)
            throw new SecretVersionConflictException(secret.Name, currentVersion);

        var store = storeRegistry.Get(secret.StoreName);
        var typeProvider = typeRegistry.Get(secret.TypeName);
        typeProvider.EnsureSupports(store.Descriptor.Name);
        var validation = await typeProvider.ValidateRotateAsync(request, secret.StoreName, cancellationToken);
        if (!validation.Succeeded)
            throw new InvalidSecretException(validation.Error);

        // The store may take its time or refuse the value, and until it has accepted it the current version stays current.
        var version = secret.NextVersion(SecretPayloads.Create(request.Value, request.ConfigurationKey, request.Metadata), request.ExpiresAt, now);
        version.Payload = await store.WriteAsync(new SecretWriteContext(secret, version, version.Payload), cancellationToken);
        secret.AddVersion(version);
    }
}
