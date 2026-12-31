using Elsa.Primitives.Contracts;
using Elsa.Primitives.Persistence;
using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Management.Create;
using Elsa.Secrets.Core.Management.Delete;
using Elsa.Secrets.Core.Management.Get;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Management.Revoke;
using Elsa.Secrets.Core.Management.Rotate;
using Elsa.Secrets.Core.Management.Test;
using Elsa.Secrets.Core.Management.Update;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Secrets.Core.Management;

/// <summary>Implements the operations behind protected secret administration.</summary>
internal sealed class DefaultSecretOperations(
    ISecretRecordStore records,
    ISecretNameValidator names,
    ISecretStoreRegistry stores,
    SecretTypeRegistry types,
    SecretAuditTrail audit,
    SecretInventoryScope inventory,
    [FromKeyedServices(typeof(Secret))] IIdentityGenerator identities,
    TimeProvider clock,
    SecretEditor editor,
    ILogger<CreateSecret>? logger = null) : ISecretOperations
{
    private readonly CreateSecret _create = new(records, names, stores, types, audit, identities, clock, logger);

    public Task<SecretMetadata> CreateAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken = default) =>
        _create.HandleAsync(tenantId, request, cancellationToken);

    public Task<PendingSecretCreation> CreatePendingAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken = default) =>
        _create.CreatePendingAsync(tenantId, request, cancellationToken);

    public Task<Page<SecretMetadata>> ListAsync(string tenantId, SecretQuery query, CancellationToken cancellationToken) =>
        new ListSecrets(records, inventory, clock).HandleAsync(tenantId, query, cancellationToken);

    public Task<SecretMetadata?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default) =>
        new GetSecret(records, names, clock).HandleAsync(tenantId, name, cancellationToken);

    public Task<SecretMetadata> RotateAsync(string tenantId, string name, RotateSecretRequest request, CancellationToken cancellationToken = default) =>
        new RotateSecret(editor, names, stores, types, clock).HandleAsync(tenantId, name, request, cancellationToken);

    public Task<SecretMetadata> UpdateAsync(string tenantId, string name, string? displayName, string? description, CancellationToken cancellationToken = default) =>
        new UpdateSecret(editor, clock).HandleAsync(tenantId, name, displayName, description, cancellationToken);

    public Task<SecretMetadata?> RevokeAsync(string tenantId, string name, CancellationToken cancellationToken = default) =>
        new RevokeSecret(editor, clock).HandleAsync(tenantId, name, cancellationToken);

    public Task<SecretTestResult> TestAsync(string tenantId, string name, CancellationToken cancellationToken = default) =>
        new TestSecret(records, names, stores, audit, clock).HandleAsync(tenantId, name, cancellationToken);

    public Task<bool> DeleteAsync(string tenantId, string name, string? expectedOwnerId = null, CancellationToken cancellationToken = default) =>
        new DeleteSecret(editor, stores).HandleAsync(tenantId, name, expectedOwnerId, cancellationToken);
}
