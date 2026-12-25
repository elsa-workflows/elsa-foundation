using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of live event admission for one engine (#6350 step 3): publishing an outside or authored event
/// to the committed waits that match it now. A member owns one operation's statements, parameters and result reading..
/// </summary>
internal abstract class LiveEventStatements
{
    internal sealed record WaitTarget(string Actor, string Reference, int Partition, string Wait);
    internal sealed record SavedWaitReceipt(string Request, string Cohort, int Count);
    internal sealed record LiveMatch(string Instance, string Wait, string Reference, int Partition);

    internal static LiveEventStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresLiveEventStatements.Instance
        : db.Database.IsSqlite() ? SqliteLiveEventStatements.Instance
        : throw new NotSupportedException("Live event admission has no statements for this database engine.");

    /// <summary>
    /// The running, unparked roots of the tenant whose committed waits match the key, in partition, actor and wait order, up to
    /// one past the turn's send limit. The selection holds until the transaction ends.
    /// </summary>
    internal abstract Task<List<WaitTarget>> ReadWaitsAsync(KernelDb db, string tenant, string qualified, CancellationToken token, string? eventId = null);

    /// <summary>
    /// One page of the running, unparked roots of the tenant whose committed waits match the key, after
    /// <paramref name="after"/> in instance and wait order. The page holds until the transaction ends.
    /// </summary>
    internal abstract Task<List<LiveMatch>> ReadLiveMatchPageAsync(KernelDb db, string tenant, string key, SubscriptionPosition? after, CancellationToken token);

    /// <summary>The saved receipt of a prepared wait handoff of the operation, or null.</summary>
    internal abstract Task<SavedWaitReceipt?> ReadWaitReceiptAsync(KernelDb db, string tenant, string operation, CancellationToken token);

    /// <summary>Saves the receipt of a prepared wait handoff; the count of rows written.</summary>
    internal abstract Task<int> InsertWaitReceiptAsync(KernelDb db, string tenant, string operation, string request, string cohort,
        int count, CancellationToken token);

    /// <summary>
    /// Enqueues one event delivery per message in the occurrence scope, kept until <paramref name="until"/>. The messages share
    /// one payload.
    /// </summary>
    internal Task EnqueueAsync(KernelDb db, List<MessageEntity> messages, long until, CancellationToken token)
    {
        db.InboxWrites.UnionWith(messages.Select(message => message.Partition));
        return InsertAsync(db, messages, until, token);
    }

    private protected abstract Task InsertAsync(KernelDb db, List<MessageEntity> messages, long until, CancellationToken token);
}
