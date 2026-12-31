namespace Elsa.AI.Core.Audit;

/// <summary>
/// Replacement contract, at most one: the query facet of the audit store. It is replaced together with
/// <see cref="IAssistantAuditSink"/> and <see cref="IAssistantAuditOwnership"/>, with <c>services.SelectAssistantAuditStore(...)</c>
/// (<c>Elsa.AI.Core.Storage.AssistantPersistenceSelection</c>); a second registration of any facet fails the assistant
/// registration validator.
/// </summary>
public interface IAssistantAuditReader
{
    /// <summary>A trusted, unscoped read for in-process callers. It is not an authorization boundary.</summary>
    Task<IReadOnlyCollection<AssistantAuditEvent>> ListAsync(string? sessionId = null, int? take = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Preview: the records of sessions associated with the query's actor and tenant,
    /// optionally narrowed to one session, newest first (ties: latest append first), at most
    /// <see cref="AssistantAuditOwnerQuery.Take"/>. Ownership filtering and ordering happen in the reader before the
    /// limit. A record whose session has no ownership association, or no session, is never returned.
    /// </summary>
    /// <remarks>
    /// The default refuses with <see cref="AssistantAuditQueryOutcome.Unsupported"/>, so a replacement that predates
    /// this query never silently falls back to a global read. Implementations throw
    /// <see cref="ArgumentException"/> for a blank actor or tenant and a limit outside 1..<see cref="AssistantAuditOwnerQuery.MaxTake"/>.
    /// </remarks>
    Task<AssistantAuditQueryResult> ListOwnedAsync(AssistantAuditOwnerQuery query, CancellationToken cancellationToken = default)
        => Task.FromResult(AssistantAuditQueryResult.Unsupported);
}

/// <summary>Preview: an owner-bounded audit query; <see cref="Take"/> must be within 1..<see cref="MaxTake"/>.</summary>
public sealed record AssistantAuditOwnerQuery(string ActorId, string TenantId, string? SessionId, int Take)
{
    public const int MaxTake = 1000;
}

/// <summary>Preview.</summary>
public sealed record AssistantAuditQueryResult(AssistantAuditQueryOutcome Outcome, IReadOnlyList<AssistantAuditEvent> Events)
{
    public static AssistantAuditQueryResult Unsupported { get; } = new(AssistantAuditQueryOutcome.Unsupported, []);

    public bool Succeeded => Outcome == AssistantAuditQueryOutcome.Succeeded;
}

/// <summary>Preview.</summary>
public enum AssistantAuditQueryOutcome
{
    /// <summary>The events are the eligible records, already filtered, ordered and limited by the owning reader.</summary>
    Succeeded,
    /// <summary>The installed reader does not support owner-bounded queries. No records are returned.</summary>
    Unsupported
}
