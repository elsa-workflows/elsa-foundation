using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of a root's live timed job across Recover and Park for one engine (#6350 step 3): reading the
/// envelopes of one job generation, adding and releasing their protected membership, and reading the root issuer key that job
/// handles derive from. A member owns one operation's statements, parameters and result reading.
/// </summary>
internal abstract class RootLiveJobStatements
{
    internal static RootLiveJobStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootLiveJobStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootLiveJobStatements.Instance
        : throw new NotSupportedException("Root live jobs have no statements for this database engine.");

    /// <summary>
    /// The id, kind, sequence and due time of at most three live envelopes of the actor's job <paramref name="generation"/>, with
    /// whether each is a valid, protected timed envelope of the actor.
    /// </summary>
    internal abstract Task<EfStore.LiveRootJobRow[]> ReadLiveMetadataAsync(KernelDb db, string actor, int partition, long generation,
        CancellationToken token);

    /// <summary>
    /// At most three live envelopes of the actor's job <paramref name="generation"/> in sequence order, held until the transaction
    /// ends where the engine locks rows.
    /// </summary>
    internal abstract Task<MessageEntity[]> ReadLiveAsync(KernelDb db, string actor, int partition, long generation,
        CancellationToken token);

    /// <summary>Protects the actor's timed envelopes <paramref name="ids"/> until timed settlement releases them.</summary>
    internal abstract Task ProtectAsync(KernelDb db, string actor, int partition, string[] ids, CancellationToken token);

    /// <summary>Releases the actor's protected timed envelopes <paramref name="ids"/>.</summary>
    internal abstract Task ReleaseAsync(KernelDb db, string actor, string[] ids, CancellationToken token);

    /// <summary>Reads the root issuer key that job handles derive from, after the engine's store format check.</summary>
    internal abstract Task<byte[]> ReadIssuerKeyAsync(KernelDb db, CancellationToken token);

    /// <summary>The database clock in milliseconds, read when a timed job pair is issued.</summary>
    internal abstract Task<long> ReadIssuanceClockAsync(KernelDb db, CancellationToken token);

    /// <summary>The id of the actor's kept, consumed job result <paramref name="id"/> of <paramref name="generation"/>, if it is there.</summary>
    internal abstract Task<string?> ReadConsumedAsync(KernelDb db, string id, string actor, int partition, long generation,
        CancellationToken token);

    /// <summary>Deletes the actor's kept, consumed job result <paramref name="consumedId"/>. Returns how many rows it deleted.</summary>
    internal abstract Task<int> ClearConsumedAsync(KernelDb db, string consumedId, string actor, int partition, CancellationToken token);

    /// <summary>Sets the consumed job result pin <paramref name="consumedId"/> at the update's <c>/*park-job-result*/</c> marker.</summary>
    internal abstract FormattableString WithParkJobResult(FormattableString update, string consumedId);

    /// <summary>Sets the live job pin <paramref name="proof"/> at the update's <c>/*park-live-job*/</c> marker.</summary>
    internal abstract FormattableString WithLiveParkJob(FormattableString update, string proof);

    /// <summary>Clears both Park job pins at the update's <c>/*park-job-result*/</c> marker.</summary>
    internal abstract FormattableString ClearParkJobPins(FormattableString update);

    /// <summary>
    /// Selects both Park job pins at the query's markers: the stored columns when <paramref name="recorded"/>, otherwise null
    /// text.
    /// </summary>
    internal abstract FormattableString SelectParkJobPins(FormattableString query, bool recorded);
}
