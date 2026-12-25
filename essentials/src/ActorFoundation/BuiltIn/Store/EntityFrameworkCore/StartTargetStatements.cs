using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of authored Event starts for one engine (#6350 step 3): a slot's registrations, the targets an
/// Event selects from them, the authorities a protected start stages, and the ordered target scan. A member owns one
/// operation's statements, parameters and result reading.
/// </summary>
internal abstract class StartTargetStatements
{
    internal sealed record SlotState(long Revision, string Fingerprint);
    internal sealed record MatchRow(string Slot, string Node, long Revision, long Bytes);
    internal sealed record TargetRow(string Id, string Slot, long Revision, string EventId, string Key,
        string? Payload, string? Authority, string? Reference, bool Birth);
    internal sealed record SettlementRow(string Id, string? Authority, string? Reference, string? Intent, bool Birth);
    internal sealed record ScanRow(long Ordinal, string Id, string Slot, long Revision,
        string EventId, string Key, string? Payload, string Authority);

    internal static StartTargetStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresStartTargetStatements.Instance
        : db.Database.IsSqlite() ? SqliteStartTargetStatements.Instance
        : throw new NotSupportedException("Authored Event starts have no statements for this database engine.");

    /// <summary>Holds the slot against a concurrent update until the transaction ends.</summary>
    internal abstract Task LockSlotAsync(KernelDb db, string tenant, string slot, CancellationToken token);

    /// <summary>The slot's stored revision and fingerprint.</summary>
    internal abstract Task<SlotState?> ReadSlotAsync(KernelDb db, string tenant, string slot, CancellationToken token);

    /// <summary>
    /// Takes the event-key locks an authored publisher takes, for the keys the slot registers now and for
    /// <paramref name="published"/>, until the transaction ends.
    /// </summary>
    internal abstract Task LockKeysAsync(KernelDb db, string tenant, string slot, IEnumerable<string> published, CancellationToken token);

    /// <summary>
    /// Moves the slot to <paramref name="revision"/>. Returns 0 when the stored revision is not lower.
    /// </summary>
    internal abstract Task<int> UpsertSlotAsync(KernelDb db, string tenant, string slot, long revision, string fingerprint, CancellationToken token);

    /// <summary>Deletes the slot's registrations. Returns how many it deleted.</summary>
    internal abstract Task<int> DeleteRegistrationsAsync(KernelDb db, string tenant, string slot, CancellationToken token);

    /// <summary>Registers the rows of <paramref name="envelope"/> in the slot. Returns how many it wrote.</summary>
    internal abstract Task<int> InsertRegistrationsAsync(KernelDb db, string tenant, string slot, string envelope, CancellationToken token);

    /// <summary>
    /// The registrations of <paramref name="key"/> with their slot's revision and authority size, up to <paramref name="limit"/>
    /// in slot and node order.
    /// </summary>
    internal abstract Task<List<MatchRow>> FindMatchesAsync(KernelDb db, string tenant, string key, int limit, CancellationToken token);

    /// <summary>
    /// Inserts the selected targets of <paramref name="identities"/> with the authority staged for
    /// <paramref name="stagedOccurrence"/>. Returns how many it wrote: a row whose slot moved is left out.
    /// </summary>
    internal abstract Task<int> InsertMatchesAsync(KernelDb db, string identities, string tenant, string key, string eventId,
        string? packedPayload, long publicationUntil, string stagedOccurrence, CancellationToken token);

    /// <summary>
    /// The next pending targets after <paramref name="after"/> in ID order, within the page size and the message content budget.
    /// </summary>
    internal abstract Task<TargetRow[]> ListTargetsAsync(KernelDb db, string tenant, string? after, CancellationToken token);

    /// <summary>The target with whether its reference has its exact birth.</summary>
    internal abstract Task<TargetRow?> ReadTargetAsync(KernelDb db, string tenant, string target, CancellationToken token);

    /// <summary>
    /// The target's admission metadata with whether its reference has its exact birth. With <paramref name="lockRow"/>, an engine
    /// whose <see cref="LocksTarget"/> is true holds the target until the transaction ends.
    /// </summary>
    internal abstract Task<SettlementRow?> CheckTargetAsync(KernelDb db, string tenant, string id, bool lockRow, CancellationToken token);

    /// <summary>
    /// Whether <see cref="CheckTargetAsync"/> takes a row lock for <paramref name="lockRow"/>. A locked row can be newer than the
    /// statement's snapshot, so the caller reads its birth again.
    /// </summary>
    internal abstract bool LocksTarget(bool lockRow);

    /// <summary>
    /// Settles the pending target on the staged birth with <paramref name="intent"/>, extending its receipt.
    /// Returns 0 when the target is settled, the birth does not match.
    /// </summary>
    internal abstract Task<int> SettleAsync(KernelDb db, string tenant, string id, PreparedRootStart stage, string intent, CancellationToken token);

    /// <summary>Deletes one page of settled targets whose receipt has expired. Returns how many it deleted.</summary>
    internal abstract Task<int> PruneSettledAsync(KernelDb db, string tenant,
        CancellationToken token);

    /// <summary>
    /// Whether the slot has moved past <paramref name="revision"/> and that revision has no pending or staged target left.
    /// </summary>
    internal abstract Task<bool> ConfirmDrainedAsync(KernelDb db, string tenant, string slot, long revision, CancellationToken token);

    /// <summary>The highest pending ordinal.</summary>
    internal abstract Task<long> ReadPendingTailAsync(KernelDb db, string tenant, CancellationToken token);

    /// <summary>
    /// The pending targets after <paramref name="after"/> through <paramref name="through"/> in ordinal order, up to
    /// <paramref name="limit"/> and the message content budget.
    /// </summary>
    internal abstract Task<ScanRow[]> ReadPendingPageAsync(KernelDb db, string tenant, long after, long through, int limit, CancellationToken token);

    /// <summary>Stages the registered authorities of <paramref name="key"/> for the occurrence. Returns how many it wrote.</summary>
    internal abstract Task<int> StageMatchesAsync(KernelDb db, string occurrence, string tenant, string key, CancellationToken token);

    /// <summary>Whether the occurrence has staged authorities.</summary>
    internal abstract Task<bool> HasStagedMatchesAsync(KernelDb db, string occurrence, CancellationToken token);

    /// <summary>
    /// The occurrence's first staged authorities in slot and node order, one past the Park page limit.
    /// </summary>
    internal abstract Task<List<MatchRow>> ReadStagedPageAsync(KernelDb db, string occurrence, CancellationToken token);

    /// <summary>Deletes the occurrence's staged authorities through the slot and node given. Returns how many it deleted.</summary>
    internal abstract Task<int> DeleteStagedPageAsync(KernelDb db, string occurrence, string lastSlot, string lastNode, CancellationToken token);

    /// <summary>Deletes the occurrence's staged authorities.</summary>
    internal abstract Task DiscardStagedAsync(KernelDb db, string occurrence, CancellationToken token);
}
