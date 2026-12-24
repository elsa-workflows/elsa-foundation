using Elsa.Secrets.Auditing;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;

namespace Elsa.Secrets.Management.Create;

internal sealed class CreateSecret(
    ISecretRepository repository,
    ISecretNameValidator nameValidator,
    ISecretStoreRegistry storeRegistry,
    ISecretTypeRegistry typeRegistry,
    SecretAuditTrail audit,
    SecretModelMapper mapper,
    TimeProvider timeProvider)
{
    public ValueTask<SecretMetadata> HandleAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken) =>
        audit.RecordFailureAsync(tenantId, "create", request.Name, async () =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
            if (!nameValidator.IsValid(request.Name, out var error))
                throw new ArgumentException(error, nameof(request));

            var normalizedName = nameValidator.Normalize(request.Name);
            var store = storeRegistry.Get(request.StoreName);
            var typeProvider = typeRegistry.Get(request.TypeName);
            typeProvider.EnsureSupports(store.Descriptor.Name);
            var validation = await typeProvider.ValidateCreateAsync(request, cancellationToken);

            if (!validation.Succeeded)
                throw new ArgumentException(validation.Error, nameof(request));

            var now = timeProvider.GetUtcNow();
            var secret = new Secret
            {
                TenantId = tenantId,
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
            var version = new SecretVersion
            {
                Version = 1,
                CreatedAt = now,
                ExpiresAt = request.ExpiresAt,
                Payload = SecretPayloads.Create(request.Value, request.ConfigurationKey, request.Metadata)
            };

            version.Payload = await store.WriteAsync(new SecretWriteContext(secret, version, version.Payload), cancellationToken);
            secret.Versions.Add(version);

            if (!await repository.TryAddAsync(secret, cancellationToken))
                throw new SecretNameInUseException(normalizedName);

            await audit.RecordAsync(tenantId, "create", normalizedName, "succeeded", null, cancellationToken);
            return mapper.Map(secret);
        }, cancellationToken);
}
