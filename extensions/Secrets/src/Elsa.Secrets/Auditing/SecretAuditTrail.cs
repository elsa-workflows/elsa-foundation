using Elsa.Secrets.Core.Auditing;

namespace Elsa.Secrets.Auditing;

/// <summary>Writes one audit record per secret operation, whether it succeeds or throws.</summary>
internal sealed class SecretAuditTrail(ISecretAuditSink sink, TimeProvider timeProvider)
{
    public ValueTask RecordAsync(string tenantId, string operation, string secretName, string outcome, string? reason, CancellationToken cancellationToken) =>
        sink.RecordAsync(new SecretOperationAuditRecord(operation, secretName, outcome, timeProvider.GetUtcNow(), tenantId, Reason: reason), cancellationToken);

    // Only the exception type name is recorded, so no secret material can leak into the audit trail.
    public async ValueTask<T> RecordFailureAsync<T>(string tenantId, string operation, string secretName, Func<ValueTask<T>> action, CancellationToken cancellationToken)
    {
        try
        {
            return await action();
        }
        catch (Exception exception)
        {
            await RecordAsync(tenantId, operation, secretName, "failed", exception.GetType().Name, cancellationToken);
            throw;
        }
    }
}
