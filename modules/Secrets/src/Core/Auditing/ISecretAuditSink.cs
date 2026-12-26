
namespace Elsa.Secrets.Core.Auditing;

public interface ISecretAuditSink
{
    ValueTask RecordAsync(SecretOperationAuditRecord record, CancellationToken cancellationToken = default);
}
