using Elsa.Primitives.Contracts;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Secrets.Management.Create;

internal sealed class CreateSecret(
    ISecretRecordStore recordStore,
    ISecretNameValidator nameValidator,
    ISecretStoreRegistry storeRegistry,
    SecretTypeRegistry typeRegistry,
    SecretAuditTrail audit,
    [FromKeyedServices(typeof(Secret))] IIdentityGenerator identities,
    TimeProvider timeProvider)
{
    public ValueTask<SecretMetadata> HandleAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken) =>
        audit.RecordFailureAsync(tenantId, "create", request.Name, async () =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
            if (!nameValidator.IsValid(request.Name, out var error))
                throw new InvalidSecretException(error);
            if (request.Tags is null)
                throw new InvalidSecretException("Secret tags cannot be null.");

            var normalizedName = nameValidator.Normalize(request.Name);
            var store = storeRegistry.Get(request.StoreName);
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

            if (!await recordStore.TryAddAsync(secret, cancellationToken))
                throw new SecretNameInUseException(normalizedName);

            await audit.RecordAsync(tenantId, "create", normalizedName, "succeeded", null, cancellationToken);
            return secret.ToMetadata(timeProvider.GetUtcNow());
        }, cancellationToken);
}
