using Elsa.Secrets.Core.Auditing;
using Microsoft.Extensions.Logging;

namespace Elsa.Secrets.Core.Management;

internal static class SecretWriteAudit
{
    public static async Task<T> RecordFailureAsync<T>(
        this SecretAuditTrail audit,
        string tenantId,
        string operation,
        string secretName,
        ILogger? logger,
        Func<Task<T>> action,
        CancellationToken cancellationToken)
    {
        try
        {
            return await action();
        }
        catch (Exception exception)
        {
            try
            {
                await audit.RecordAsync(tenantId, operation, secretName, "failed", exception.GetType().Name, cancellationToken);
            }
            catch (Exception auditFailure)
            {
                // Preserve the original failure and keep sensitive exception messages out of the fallback log.
                logger?.LogWarning("Failed to audit secret operation {Operation} with {FailureType}.", operation, auditFailure.GetType().Name);
            }
            throw;
        }
    }
}
