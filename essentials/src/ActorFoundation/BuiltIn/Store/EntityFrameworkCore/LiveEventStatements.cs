using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of live event admission for one engine (#6350 step 3): publishing an outside or authored event
/// to the committed waits that match it now. A member owns one operation's statements, parameters and result reading.
/// <c>bindSource</c> is the caller's source check, applied to the member's statement text.
/// </summary>
internal abstract class LiveEventStatements
{
    internal sealed record WaitTarget(bool SourceReady, string? Actor, string? Reference, int? Partition, string? Wait);
    internal sealed record ReceiptState(bool SourceReady, bool Duplicate);
    internal sealed record SavedWaitReceipt(string Request, string Cohort, int Count);
    internal sealed record LiveMatch(bool SourceReady, string? Instance, string? Wait, string? Reference, int? Partition);

    internal static LiveEventStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresLiveEventStatements.Instance
        : db.Database.IsSqlite() ? SqliteLiveEventStatements.Instance
        : throw new NotSupportedException("Live event admission has no statements for this database engine.");

    /// <summary>Whether a receipt of the held publication is still kept at <paramref name="now"/>, with whether the source is ready.</summary>
    internal abstract Task<ReceiptState> ReadHeldReceiptAsync(KernelDb db, string qualified, string digest, long now,
        Func<FormattableString, FormattableString> bindSource, CancellationToken token);

    /// <summary>
    /// The clock a held publication's receipt and deadline use, once its waits are selected. <paramref name="now"/> is the clock
    /// the caller read before.
    /// </summary>
    internal abstract Task<long> ReadPublishClockAsync(KernelDb db, long now, CancellationToken token);

    /// <summary>
    /// Keeps the held publication's receipt until <paramref name="until"/>, replacing one that lapsed before
    /// <paramref name="now"/>. Returns 0 when a kept receipt holds it or the source is not ready.
    /// </summary>
    internal abstract Task<int> ClaimHeldReceiptAsync(KernelDb db, string qualified, string digest, long until, long now,
        Func<FormattableString, FormattableString> bindSource, CancellationToken token);

    /// <summary>Records the authored publication's receipt. Returns 0 when the source is not ready.</summary>
    internal abstract Task<int> InsertAuthoredReceiptAsync(KernelDb db, string key, string id, long until,
        Func<FormattableString, FormattableString> bindSource, CancellationToken token);

    /// <summary>
    /// The running, unparked roots of the tenant whose committed waits match the key, in partition, actor and wait order, up to
    /// one past the turn's send limit. The first row always carries whether the source is ready; with no match it is the only
    /// row and names no actor. The selection holds until the transaction ends.
    /// </summary>
    internal abstract Task<List<WaitTarget>> ReadWaitsAsync(KernelDb db, string tenant, string qualified,
        Func<FormattableString, FormattableString> bindSource, CancellationToken token, string? eventId = null);

    /// <summary>
    /// One page of the running, unparked roots of the tenant whose committed waits match the key, after
    /// <paramref name="after"/> in instance and wait order. The first row always carries whether the source is ready; with no
    /// match it is the only row and names no instance. The page holds until the transaction ends.
    /// </summary>
    internal abstract Task<List<LiveMatch>> ReadLiveMatchPageAsync(KernelDb db, string tenant, string key, SubscriptionPosition? after,
        Func<FormattableString, FormattableString> bindSource, CancellationToken token);

    /// <summary>The saved receipt of a prepared wait handoff of the operation in the ready source, or null.</summary>
    internal abstract Task<SavedWaitReceipt?> ReadWaitReceiptAsync(KernelDb db, string tenant, string operation,
        Func<FormattableString, FormattableString> bindSource, CancellationToken token);

    /// <summary>Saves the receipt of a prepared wait handoff in the ready source; the count of rows written.</summary>
    internal abstract Task<int> InsertWaitReceiptAsync(KernelDb db, string tenant, string operation, string request, string cohort,
        int count, Func<FormattableString, FormattableString> bindSource, CancellationToken token);

    /// <summary>
    /// Enqueues one event delivery per message in the occurrence scope, kept until <paramref name="until"/>. The messages share
    /// one payload. <paramref name="source"/> names the placeholder <paramref name="bindSource"/> resolves.
    /// </summary>
    internal Task EnqueueAsync(KernelDb db, List<MessageEntity> messages, long until,
        Func<FormattableString, FormattableString> bindSource, string source, CancellationToken token)
    {
        db.InboxWrites.UnionWith(messages.Select(message => message.Partition));
        return InsertAsync(db, messages, until, bindSource, source, token);
    }

    private protected abstract Task InsertAsync(KernelDb db, List<MessageEntity> messages, long until,
        Func<FormattableString, FormattableString> bindSource, string source, CancellationToken token);
}
