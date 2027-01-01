using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;

namespace Elsa.Secrets.Core.Management.Test;

internal sealed class TestSecret(
    ISecretRecordStore recordStore,
    ISecretNameValidator nameValidator,
    ISecretStoreRegistry storeRegistry,
    SecretAuditTrail audit,
    TimeProvider timeProvider)
{
    public async Task<SecretTestResult> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        var secret = await recordStore.FindAsync(tenantId, nameValidator.Normalize(name), cancellationToken);
        if (secret is null or { Status: SecretStatus.Deleted })
            return SecretTestResult.Failure("not-found", "Secret not found.");

        if (secret.GetLatestActiveVersion(timeProvider.GetUtcNow()) is not { } version)
            return SecretTestResult.Failure("inactive", "Secret has no active version.");

        var result = await storeRegistry.Get(secret.StoreName).TestAsync(new SecretTestContext(secret, version), cancellationToken);
        await audit.RecordAsync(tenantId, "test", secret.Name, secret.Id, result.Succeeded ? "succeeded" : "failed", result.Code, cancellationToken);
        return result;
    }
}
