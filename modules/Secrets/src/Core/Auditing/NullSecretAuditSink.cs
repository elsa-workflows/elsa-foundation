namespace Elsa.Secrets.Core.Auditing;

public sealed class NullSecretAuditSink : ISecretAuditSink
{
    public ValueTask RecordAsync(SecretOperationAuditRecord record, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
}
