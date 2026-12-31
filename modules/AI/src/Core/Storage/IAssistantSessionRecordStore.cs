using Elsa.AI.Core.Sessions;

namespace Elsa.AI.Core.Storage;

/// <summary>
/// Preview replacement contract: the record of every session aggregate behind the default session owner. At most
/// one implementation may be registered; select a replacement with
/// <c>services.SelectAssistantSessionRecordStore(...)</c> (<c>Elsa.AI.Core.Storage.AssistantPersistenceSelection</c>), which
/// replaces only the process-local default and refuses a second selection.
/// </summary>
/// <remarks>
/// The default session owner writes through this store before it applies a change in memory, and hydrates a
/// session from it before acting on a session it has not loaded. One aggregate covers the session (policy, revision
/// and ownership), its messages and context, the paused turn, its proposals with their outcomes, and the
/// duplicate-detection keys. Each write is atomic and is guarded on the writer's owner token and fence; the same
/// write extends the owner's lease, or re-acquires a lapsed lease that no other owner took over. Implementations
/// return copies: a caller never shares mutable state with the store.
/// </remarks>
public interface IAssistantSessionRecordStore
{
    /// <summary>
    /// Whether every write is guarded on the current owner and fence. A store that cannot fence cannot back durable
    /// recovery, because a stale process could then continue a turn: selecting one fails startup
    /// (the assistant durable-recovery validator).
    /// </summary>
    bool SupportsFencing { get; }

    /// <summary>Records a new aggregate owned by <paramref name="ownerToken"/>; refuses an identity that is already recorded.</summary>
    Task<AssistantSessionRecordResult> CreateAsync(AssistantSessionRecord record, string ownerToken, CancellationToken cancellationToken = default);

    /// <summary>Reads one aggregate for hydration, or null when it is not recorded.</summary>
    Task<AssistantSessionRecord?> LoadAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes ownership when the aggregate has no owner, its lease has lapsed, or <paramref name="ownerToken"/> already
    /// owns it. A takeover increments the fence. A live lease held by another owner returns
    /// <see cref="AssistantSessionRecordOutcome.OwnedElsewhere"/>.
    /// </summary>
    Task<AssistantSessionRecordResult> AcquireOwnershipAsync(string sessionId, string ownerToken, CancellationToken cancellationToken = default);

    /// <summary>Releases the lease when <paramref name="fence"/> is still current; otherwise a no-op.</summary>
    Task ReleaseOwnershipAsync(string sessionId, AssistantSessionFence fence, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes one transition atomically when its fence is current, inserting its keys all or nothing, and extends
    /// the lease. A stale fence returns <see cref="AssistantSessionRecordOutcome.OwnershipLost"/>; a key recorded with a
    /// different value returns <see cref="AssistantSessionRecordOutcome.KeyConflict"/>. Neither changes anything.
    /// </summary>
    Task<AssistantSessionRecordResult> WriteAsync(AssistantSessionRecordWrite write, CancellationToken cancellationToken = default);

    /// <summary>The session that owns a proposal, or null when the proposal is not recorded.</summary>
    Task<string?> FindProposalSessionAsync(string proposalId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The recorded sessions of the query's actor and tenant, filtered before ordering and the limit. Implementations
    /// throw <see cref="ArgumentException"/> for a blank actor or tenant and a limit outside 1..<see cref="AssistantSessionOwnerQuery.MaxTake"/>.
    /// </summary>
    Task<AssistantSessionSummaryPage> ListOwnedAsync(AssistantSessionOwnerQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// The plain owner columns of one recorded session, or null when it is not recorded. This read takes no ownership,
    /// extends no lease and writes nothing, so authorization can run on it before any hydration. The default reads
    /// <see cref="LoadAsync"/>; a store that protects its payloads overrides it to read the owner columns only.
    /// </summary>
    async Task<AssistantSessionOwner?> FindOwnerAsync(string sessionId, CancellationToken cancellationToken = default)
        => await LoadAsync(sessionId, cancellationToken) is { } record ? new(record.Session.ActorId, record.Session.TenantId) : null;
}
