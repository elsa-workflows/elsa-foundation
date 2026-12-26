using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Management.Create;
using Elsa.Secrets.Management.Delete;
using Elsa.Secrets.Management.Get;
using Elsa.Secrets.Management.Rotate;

namespace Elsa.Secrets.Management;

/// <summary>What other modules may do with secrets. Everything else is reachable over HTTP only.</summary>
internal sealed class SecretManager(CreateSecret create, GetSecret get, RotateSecret rotate, DeleteSecret delete) : ISecretManager
{
    public ValueTask<SecretMetadata> CreateAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken = default) => create.HandleAsync(tenantId, request, cancellationToken);
    public ValueTask<SecretMetadata?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default) => get.HandleAsync(tenantId, name, cancellationToken);
    public ValueTask<SecretMetadata> RotateAsync(string tenantId, string name, RotateSecretRequest request, CancellationToken cancellationToken = default) => rotate.HandleAsync(tenantId, name, request, cancellationToken);
    public ValueTask<bool> DeleteAsync(string tenantId, string name, CancellationToken cancellationToken = default) => delete.HandleAsync(tenantId, name, cancellationToken);
}
