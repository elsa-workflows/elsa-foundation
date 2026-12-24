using System.Collections.Concurrent;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;

namespace Elsa.Secrets.Management.Rotate;

internal sealed class RotateSecret(
    SecretEditor editor,
    ISecretNameValidator nameValidator,
    ISecretStoreRegistry storeRegistry,
    ISecretTypeRegistry typeRegistry,
    SecretModelMapper mapper,
    TimeProvider timeProvider)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.Ordinal);

    public async ValueTask<SecretMetadata> HandleAsync(string tenantId, string name, RotateSecretRequest request, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        var gate = Gates.GetOrAdd($"{tenantId}\u001f{nameValidator.Normalize(name)}", static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            return mapper.Map(await editor.EditAsync(
                tenantId,
                name,
                "rotate",
                secret => AddVersionAsync(secret, request, cancellationToken),
                cancellationToken,
                // The secret was at the expected version when it was loaded, so losing the save means it no longer is.
                lostSave: request.ExpectedVersion is { } expected ? secret => new SecretVersionConflictException(secret.Name, expected) : null));
        }
        finally
        {
            gate.Release();
        }
    }

    private async ValueTask AddVersionAsync(Secret secret, RotateSecretRequest request, CancellationToken cancellationToken)
    {
        var currentVersion = secret.LatestActiveVersion?.Version;
        if (request.ExpectedVersion is { } expected && currentVersion != expected)
            throw new SecretVersionConflictException(secret.Name, currentVersion);

        var store = storeRegistry.Get(secret.StoreName);
        var typeProvider = typeRegistry.Get(secret.TypeName);
        typeProvider.EnsureSupports(store.Descriptor.Name);
        var validation = await typeProvider.ValidateRotateAsync(request, secret.StoreName, cancellationToken);
        if (!validation.Succeeded)
            throw new ArgumentException(validation.Error, nameof(request));

        // The store may take its time or refuse the value, and until it has accepted it the current version stays current.
        var version = secret.NextVersion(SecretPayloads.Create(request.Value, request.ConfigurationKey, request.Metadata), request.ExpiresAt, timeProvider.GetUtcNow());
        version.Payload = await store.WriteAsync(new SecretWriteContext(secret, version, version.Payload), cancellationToken);
        secret.AddVersion(version);
    }
}
