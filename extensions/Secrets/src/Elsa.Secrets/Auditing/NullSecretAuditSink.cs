using Elsa.Secrets.Core.Auditing;

namespace Elsa.Secrets.Auditing;

public sealed class NullSecretAuditSink : ISecretAuditSink
{
    public ValueTask RecordAsync(SecretOperationAuditRecord record, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
}
