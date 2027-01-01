using Elsa.Primitives.Contracts;
using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Microsoft.Extensions.Logging;

namespace Elsa.Secrets.Core.Management.Create;

internal sealed class CreateSecret(
    ISecretRecordStore recordStore,
    ISecretNameValidator nameValidator,
    ISecretStoreRegistry storeRegistry,
    SecretTypeRegistry typeRegistry,
    SecretAuditTrail audit,
    IIdentityGenerator identities,
    TimeProvider timeProvider,
    ILogger<CreateSecret>? logger = null)
{
    public Task<SecretMetadata> HandleAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken) =>
        SecretWriteAudit.RunAsync(audit, tenantId, "create", request.Name, logger, async attempt =>
        {
            var (secret, normalizedName) = await PrepareAsync(tenantId, request, pending: false, cancellationToken);
            if (!await recordStore.TryAddAsync(secret, cancellationToken))
                throw new SecretNameInUseException(normalizedName);

            attempt.SecretId = secret.Id;
            // Issuing a one-time authorization still requires audit delivery.
            await attempt.RecordSuccessAsync(normalizedName, requireDelivery: request.PendingWrite is not null, cancellationToken);
            return secret.ToMetadata(timeProvider.GetUtcNow());
        }, cancellationToken);

    public Task<PendingSecretCreation> CreatePendingAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken) =>
        SecretWriteAudit.RunAsync(audit, tenantId, "create", request.Name, logger, async attempt =>
        {
            var (secret, normalizedName) = await PrepareAsync(tenantId, request, pending: true, cancellationToken);
            var saved = await recordStore.SaveAsync(secret, expectedRevision: null, cancellationToken);
            if (saved.Status == SecretRevisionSaveStatus.Conflict)
                throw new SecretNameInUseException(normalizedName);
            if (saved.Status != SecretRevisionSaveStatus.Saved || string.IsNullOrEmpty(saved.Revision))
                throw new InvalidOperationException("The secret store did not confirm the creation revision.");

            attempt.SecretId = secret.Id;
            var creation = TrackCreation(tenantId, normalizedName, secret.Id, saved.Revision);
            try
            {
                await attempt.RecordSuccessAsync(normalizedName, requireDelivery: true, cancellationToken);
                return creation;
            }
            catch
            {
                // The caller has no receipt yet, so it cannot withdraw this write itself.
                try
                {
                    await creation.RollBackAsync();
                }
                catch (Exception failure)
                {
                    logger?.LogWarning("Rollback of secret {SecretName} failed with {FailureType} after its audit failed.",
                        normalizedName, failure.GetType().Name);
                }
                throw;
            }
        }, cancellationToken);

    private async Task<(Secret Secret, string NormalizedName)> PrepareAsync(
        string tenantId, CreateSecretRequest request, bool pending, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        if (!nameValidator.IsValid(request.Name, out var error))
            throw new InvalidSecretException(error);
        if (request.Tags is null)
            throw new InvalidSecretException("Secret tags cannot be null.");

        var normalizedName = nameValidator.Normalize(request.Name);
        var store = storeRegistry.Get(request.StoreName);
        if ((pending || request.OwnerId is not null) && !store.IsRecordBacked)
            throw new SecretStoreConfigurationException("Managed and pending secrets require a store that can withdraw a payload with its record.");

        var typeProvider = typeRegistry.Get(request.TypeName);
        typeProvider.EnsureSupports(store.Descriptor.Name);
        var validation = await typeProvider.ValidateCreateAsync(request, cancellationToken);

        if (!validation.Succeeded)
            throw new InvalidSecretException(validation.Error);

        var now = timeProvider.GetUtcNow();
        var secret = new Secret
        {
            Id = identities.Generate(),
            TenantId = tenantId,
            OwnerId = request.OwnerId,
            PendingWrite = request.PendingWrite,
            Name = request.Name.Trim(),
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? request.Name.Trim() : request.DisplayName.Trim(),
            Description = request.Description,
            TypeName = request.TypeName,
            StoreName = request.StoreName,
            Scope = request.Scope,
            Tags = new HashSet<string>(request.Tags, StringComparer.OrdinalIgnoreCase),
            CreatedAt = now
        };
        // Settled before a store holds anything: the bound counts the secret's id, which exists only from here on.
        SecretNameConstraints.ValidateKeyLength(tenantId, normalizedName, secret.Id);
        var version = secret.NextVersion(SecretPayloads.Create(request.Value, request.ConfigurationKey, request.Metadata), request.ExpiresAt, now);
        version.Payload = await store.WriteAsync(new SecretWriteContext(secret, version, version.Payload), cancellationToken);
        secret.AddVersion(version);
        return (secret, normalizedName);
    }

    // Keep only the identity and the revision returned by the insert. Never retain the submitted value.
    private PendingSecretCreation TrackCreation(string tenantId, string name, string id, string revision) =>
        new(async () =>
        {
            var current = await recordStore.FindWithRevisionAsync(tenantId, name, CancellationToken.None);
            if (current is null || current.Secret.Id != id || current.Revision != revision || current.Secret.Status == SecretStatus.Deleted)
                return;

            current.Secret.Status = SecretStatus.Deleted;
            current.Secret.UpdatedAt = timeProvider.GetUtcNow();
            var result = await recordStore.SaveAsync(current.Secret, revision, CancellationToken.None);
            if (result.Status == SecretRevisionSaveStatus.Saved)
                await audit.RecordAsync(tenantId, "rollback", name, id, "succeeded", null, CancellationToken.None);
        });
}
