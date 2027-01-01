using System.Text.Json.Serialization;

namespace Elsa.Secrets.Core.Auditing;

/// <summary>One operation on a secret, without any of its values.</summary>
/// <param name="SecretId">The record the operation identified. Null when no matching record was established, even if another secret holds the name.</param>
/// <param name="ActorId">The signed-in caller whose request ran the operation: the Elsa user id, or the identity provider's subject for a caller without one. Null without a signed-in caller, as when a background workflow reads a secret.</param>
public sealed record SecretOperationAuditRecord(
    string Operation,
    string SecretName,
    [property: JsonRequired] string? SecretId,
    string Outcome,
    DateTimeOffset Timestamp,
    string TenantId,
    string? ActorId = null,
    string? Reason = null);
