using Elsa.Secrets.Core.Management;

namespace Elsa.Secrets.Core.Auditing;

/// <summary>Records metadata for default and host-provided secret operations using the current scope's actor and clock.</summary>
public sealed class SecretAuditTrail(ISecretAuditSink sink, TimeProvider timeProvider, IEnumerable<ISecretCaller> callers)
{
    private readonly ISecretCaller? _caller = callers.ToArray() switch
    {
        [] => null,
        [var caller] => caller,
        _ => throw new InvalidOperationException("Register only one ISecretCaller for audit attribution.")
    };

    public ValueTask RecordAsync(
        string tenantId,
        string operation,
        string secretName,
        string? secretId,
        string outcome,
        string? reason,
        CancellationToken cancellationToken = default) =>
        sink.RecordAsync(new SecretOperationAuditRecord(operation, secretName, secretId, outcome, timeProvider.GetUtcNow(), tenantId, _caller?.ActorId, reason), cancellationToken);
}
