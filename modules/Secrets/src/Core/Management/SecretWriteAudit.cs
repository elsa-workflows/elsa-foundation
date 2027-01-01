using Elsa.Secrets.Core.Auditing;
using Microsoft.Extensions.Logging;

namespace Elsa.Secrets.Core.Management;

internal sealed class SecretWriteAudit
{
    // One instance per attempt. A later name lookup could identify a different secret.
    public string? SecretId { get; set; }

    public static async Task<T> RunAsync<T>(
        SecretAuditTrail audit,
        string tenantId,
        string operation,
        string secretName,
        ILogger? logger,
        Func<SecretWriteAudit, Task<T>> action,
        CancellationToken cancellationToken)
    {
        var attempt = new SecretWriteAudit();
        try
        {
            return await action(attempt);
        }
        catch (Exception exception)
        {
            try
            {
                await audit.RecordAsync(tenantId, operation, secretName, attempt.SecretId, "failed", exception.GetType().Name, cancellationToken);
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
