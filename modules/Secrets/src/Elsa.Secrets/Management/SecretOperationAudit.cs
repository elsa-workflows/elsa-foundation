using Elsa.Secrets.Core.Auditing;

namespace Elsa.Secrets.Management;

internal static class SecretOperationAudit
{
    // Only the exception type name is recorded, so no secret material can leak into the audit trail.
    internal static async ValueTask<T> RecordFailureAsync<T>(this SecretAuditTrail audit, string tenantId, string operation, string secretName, Func<ValueTask<T>> action, CancellationToken cancellationToken)
    {
        try
        {
            return await action();
        }
        catch (Exception exception)
        {
            await audit.RecordAsync(tenantId, operation, secretName, "failed", exception.GetType().Name, cancellationToken);
            throw;
        }
    }
}
