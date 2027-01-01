using Elsa.Secrets.Core.Auditing;
using Microsoft.Extensions.Logging;

namespace Elsa.Secrets.Core.Management;

internal sealed class SecretWriteAudit(SecretAuditTrail audit, string tenantId, string operation, ILogger? logger)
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
        var attempt = new SecretWriteAudit(audit, tenantId, operation, logger);
        try
        {
            return await action(attempt);
        }
        catch (Exception exception)
        {
            await attempt.RecordOutcomeAsync(secretName, "failed", exception.GetType().Name, requireDelivery: false, cancellationToken);
            throw;
        }
    }

    public Task RecordSuccessAsync(string name, bool requireDelivery, CancellationToken cancellationToken) =>
        RecordOutcomeAsync(name, "succeeded", null, requireDelivery, cancellationToken);

    private async Task RecordOutcomeAsync(string name, string outcome, string? reason, bool requireDelivery, CancellationToken cancellationToken)
    {
        try
        {
            await audit.RecordAsync(tenantId, operation, name, SecretId, outcome, reason, cancellationToken);
        }
        catch (Exception auditFailure) when (!requireDelivery)
        {
            try
            {
                // A sink may put secret material in its exception. Only report the type.
                logger?.LogWarning("Audit delivery failed for secret {Operation} ({SecretId}, {Outcome}) with {FailureType}.",
                    operation, SecretId, outcome, auditFailure.GetType().Name);
            }
            catch (Exception)
            {
                // The default audit sink and this warning can share a failing logging provider.
                // Neither failure can turn a committed write into a retry or hide the original error.
            }
        }
    }
}
