using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of public Event live waits for one engine (#6350 step 3): the cursor a new ordinary wait keeps
/// over the key's retained publications, its catch-up, and the receipts of the deliveries it made. A member owns one
/// operation's statements, parameters and result reading.
/// </summary>
internal abstract class LiveWaitStatements
{
    internal sealed record Position(string Reference, int Partition, long After, long Through, long RetainFrom);
    internal sealed record Publication(long? PageEnd, long? Ordinal, string? Occurrence, long? KeepUntil, string? EventId,
        string? Payload, bool? PayloadEscaped);

    internal static LiveWaitStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresLiveWaitStatements.Instance
        : db.Database.IsSqlite() ? SqliteLiveWaitStatements.Instance
        : throw new NotSupportedException("Public Event live waits have no statements for this database engine.");

    /// <summary>
    /// The indexes of the proposed waits in <paramref name="packed"/> that have no subscription yet.
    /// </summary>
    internal abstract Task<List<int>> FindAbsentAsync(KernelDb db, string packed,
        CancellationToken token);

    /// <summary>
    /// Gives each running, unparked root's wait in <paramref name="packed"/> a cursor through the key's latest publication.
    /// Returns how many it wrote.
    /// </summary>
    internal abstract Task<int> InsertCursorsAsync(KernelDb db, string tenant, string packed, long retainedFrom, CancellationToken token);

    /// <summary>One live wait that has publications to catch up.</summary>
    internal abstract Task<RootPublicEventLiveWaits.Candidate?> FindCatchUpAsync(KernelDb db,
        CancellationToken token);

    /// <summary>
    /// The candidate's cursor and its root's address while the root runs unparked, held until the transaction ends. Null when the wait
    /// is inactive.
    /// </summary>
    internal abstract Task<Position?> ReadPositionAsync(KernelDb db, RootPublicEventLiveWaits.Candidate candidate, CancellationToken token);

    /// <summary>Deletes the cursor of an inactive wait. Returns how many it deleted.</summary>
    internal abstract Task<int> DeleteCursorAsync(KernelDb db, RootPublicEventLiveWaits.Candidate candidate, CancellationToken token);

    /// <summary>The first retained publication in the cursor's next ordinal page, with the page's end.</summary>
    internal abstract Task<Publication> ReadPublicationAsync(KernelDb db, RootPublicEventLiveWaits.Candidate candidate, Position position, CancellationToken token);

    /// <summary>Moves the cursor from <paramref name="after"/> to <paramref name="through"/>. Returns how many it moved.</summary>
    internal abstract Task<int> AdvanceCursorAsync(KernelDb db, RootPublicEventLiveWaits.Candidate candidate, long after, long through, CancellationToken token);

    /// <summary>Records the publication's deliveries. Returns how many it recorded.</summary>
    internal abstract Task<int> RememberPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds, CancellationToken token);

    /// <summary>Records the publication's deliveries that have no receipt yet. Returns the ones it recorded.</summary>
    internal abstract Task<List<string>> ClaimPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds, CancellationToken token);

    /// <summary>Records one delivery of the publication. Returns 0 when it already has a receipt.</summary>
    internal abstract Task<int> RememberAsync(KernelDb db, string occurrence, string delivery, CancellationToken token);
}
