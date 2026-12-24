namespace Elsa.Secrets.Core.Auditing;

public sealed record SecretOperationAuditRecord(
    string Operation,
    string SecretName,
    string Outcome,
    DateTimeOffset Timestamp,
    string TenantId,
    string? ActorId = null,
    string? Reason = null);
