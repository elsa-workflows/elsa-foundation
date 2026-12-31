using System.Runtime.CompilerServices;
using Elsa.Primitives.Persistence;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Stores;

namespace Elsa.Secrets.Tests.Support;

internal sealed class ObservedSecretOperations(ISecretOperations selected, List<string> calls) : ISecretOperations
{
    private ISecretOperations Record([CallerMemberName] string operation = "")
    {
        calls.Add(operation);
        return selected;
    }

    public Task<SecretMetadata> CreateAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken) =>
        Record().CreateAsync(tenantId, request, cancellationToken);

    public Task<PendingSecretCreation> CreatePendingAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken) =>
        Record().CreatePendingAsync(tenantId, request, cancellationToken);

    public Task<Page<SecretMetadata>> ListAsync(string tenantId, SecretQuery query, CancellationToken cancellationToken) =>
        Record().ListAsync(tenantId, query, cancellationToken);

    public Task<SecretMetadata?> FindAsync(string tenantId, string name, CancellationToken cancellationToken) =>
        Record().FindAsync(tenantId, name, cancellationToken);

    public Task<SecretMetadata> RotateAsync(string tenantId, string name, RotateSecretRequest request, CancellationToken cancellationToken) =>
        Record().RotateAsync(tenantId, name, request, cancellationToken);

    public Task<SecretMetadata> UpdateAsync(string tenantId, string name, string? displayName, string? description, CancellationToken cancellationToken) =>
        Record().UpdateAsync(tenantId, name, displayName, description, cancellationToken);

    public Task<SecretMetadata?> RevokeAsync(string tenantId, string name, CancellationToken cancellationToken) =>
        Record().RevokeAsync(tenantId, name, cancellationToken);

    public Task<SecretTestResult> TestAsync(string tenantId, string name, CancellationToken cancellationToken) =>
        Record().TestAsync(tenantId, name, cancellationToken);

    public Task<bool> DeleteAsync(string tenantId, string name, string? expectedOwnerId, CancellationToken cancellationToken) =>
        Record().DeleteAsync(tenantId, name, expectedOwnerId, cancellationToken);
}
