namespace Elsa.Weaver.Core.Audit;

/// <summary>
/// Replacement contract, at most one: the query facet of the audit store. It is replaced together with
/// <see cref="IWeaverAuditSink"/> and <see cref="IWeaverAuditOwnership"/>, with <c>services.SelectWeaverAuditStore(...)</c>
/// (<c>Elsa.Weaver.WeaverPersistenceSelection</c>); a second registration of any facet fails the Weaver
/// registration validator.
/// </summary>
public interface IWeaverAuditReader
{
    /// <summary>A trusted, unscoped read for in-process callers. It is not an authorization boundary.</summary>
    Task<IReadOnlyCollection<WeaverAuditEvent>> ListAsync(string? sessionId = null, int? take = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Preview: the records of sessions associated with the query's actor and tenant,
    /// optionally narrowed to one session, newest first (ties: latest append first), at most
    /// <see cref="WeaverAuditOwnerQuery.Take"/>. Ownership filtering and ordering happen in the reader before the
    /// limit. A record whose session has no ownership association, or no session, is never returned.
    /// </summary>
    /// <remarks>
    /// The default refuses with <see cref="WeaverAuditQueryOutcome.Unsupported"/>, so a replacement that predates
    /// this query never silently falls back to a global read. Implementations throw
    /// <see cref="ArgumentException"/> for a blank actor or tenant and a limit outside 1..<see cref="WeaverAuditOwnerQuery.MaxTake"/>.
    /// </remarks>
    Task<WeaverAuditQueryResult> ListOwnedAsync(WeaverAuditOwnerQuery query, CancellationToken cancellationToken = default)
        => Task.FromResult(WeaverAuditQueryResult.Unsupported);
}

/// <summary>Preview: an owner-bounded audit query; <see cref="Take"/> must be within 1..<see cref="MaxTake"/>.</summary>
public sealed record WeaverAuditOwnerQuery(string ActorId, string TenantId, string? SessionId, int Take)
{
    public const int MaxTake = 1000;
}

/// <summary>Preview.</summary>
public sealed record WeaverAuditQueryResult(WeaverAuditQueryOutcome Outcome, IReadOnlyList<WeaverAuditEvent> Events)
{
    public static WeaverAuditQueryResult Unsupported { get; } = new(WeaverAuditQueryOutcome.Unsupported, []);

    public bool Succeeded => Outcome == WeaverAuditQueryOutcome.Succeeded;
}

/// <summary>Preview.</summary>
public enum WeaverAuditQueryOutcome
{
    /// <summary>The events are the eligible records, already filtered, ordered and limited by the owning reader.</summary>
    Succeeded,
    /// <summary>The installed reader does not support owner-bounded queries. No records are returned.</summary>
    Unsupported
}
