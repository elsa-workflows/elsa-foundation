namespace Elsa.Secrets.Core.Auditing;

/// <summary>One operation on a secret, without any of its values.</summary>
/// <param name="ActorId">The signed-in caller whose request ran the operation: the Elsa user id, or the identity provider's subject for a caller without one. Null without a signed-in caller, as when a background workflow reads a secret.</param>
public sealed record SecretOperationAuditRecord(
    string Operation,
    string SecretName,
    string Outcome,
    DateTimeOffset Timestamp,
    string TenantId,
    string? ActorId = null,
    string? Reason = null);
