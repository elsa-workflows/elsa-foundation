namespace Elsa.Foundation.Identity.Core.Security;

/// <summary>
/// Receives every audit event. The request waits for it, also when the caller has gone, so a slow destination needs a queue.
/// A sink that throws loses the event; it does not undo what the event reports.
/// </summary>
public interface IAuditEventSink
{
    ValueTask EmitAsync(AuditEvent auditEvent);
}

/// <summary>Records who did what to which target. It never carries a credential, a token or a workflow value.</summary>
/// <param name="Id">Identifies this event.</param>
/// <param name="Timestamp">When it happened.</param>
/// <param name="Category">The kind of action, for filtering.</param>
/// <param name="Action">The stable name of the action, such as <c>signin.complete</c>.</param>
/// <param name="Actor">The id of the user who acts, or <c>anonymous</c> when nobody is signed in.</param>
/// <param name="Target">The id of what was acted on. For a sign-in that is the user, when known.</param>
/// <param name="Outcome">Whether the action was carried out.</param>
/// <param name="TenantId">The tenant of the target, when it has one.</param>
/// <param name="Detail">More ids and reasons that belong to the action.</param>
public sealed record AuditEvent(
    string Id,
    DateTimeOffset Timestamp,
    AuditEventCategory Category,
    string Action,
    string Actor,
    string Target,
    AuditEventOutcome Outcome,
    string? TenantId,
    IReadOnlyDictionary<string, string> Detail);

public enum AuditEventCategory
{
    Authentication,
    IdentityChange,
    CredentialLifecycle,
    DataAccess,

    /// <summary>Someone intervened in running work.</summary>
    Operation
}

public enum AuditEventOutcome
{
    Success,
    Denied,
    Failure
}
