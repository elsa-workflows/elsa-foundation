using Elsa.Secrets.Core.Management;
using Microsoft.Extensions.Logging;

namespace Elsa.Secrets.Core.Auditing;

/// <summary>Records metadata for default and host-provided secret operations using the current scope's actor and clock.</summary>
public sealed class SecretAuditTrail(ISecretAuditSink sink, TimeProvider timeProvider, IEnumerable<ISecretCaller> callers, ILogger<SecretAuditTrail>? logger = null)
{
    private readonly ISecretCaller? _caller = callers.ToArray() switch
    {
        [] => null,
        [var caller] => caller,
        _ => throw new InvalidOperationException("Register only one ISecretCaller for audit attribution.")
    };

    public ValueTask RecordAsync(string tenantId, string operation, string secretName, string outcome, string? reason, CancellationToken cancellationToken = default) =>
        sink.RecordAsync(new SecretOperationAuditRecord(operation, secretName, outcome, timeProvider.GetUtcNow(), tenantId, _caller?.ActorId, reason), cancellationToken);

    internal async Task<T> RecordFailureAsync<T>(string tenantId, string operation, string secretName, Func<Task<T>> action, CancellationToken cancellationToken)
    {
        try
        {
            return await action();
        }
        catch (Exception exception)
        {
            try
            {
                await RecordAsync(tenantId, operation, secretName, "failed", exception.GetType().Name, cancellationToken);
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
