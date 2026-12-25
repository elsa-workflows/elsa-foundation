using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of a root's authored publication across its Park for one engine (#6350 step 3): keeping the ticket
/// a Park consumed, reading it back, and requeueing it when the Park reopens. A member owns one operation's statements,
/// parameters and result reading.
/// </summary>
internal abstract class ParkPublicationStatements
{
    internal sealed record KeptPublication(string Id, string Target, int Partition, long Seq, int Attempts,
        string? Start, string? Payload)
    {
        internal RootPublicEventTicket Decode() => RootPublicEventTicket.Decode(new MessageEntity
        {
            Id = Id, InboxScope = RootPublicEventTicket.Scope, Target = Target, Partition = Partition,
            Kind = Kinds.Publish, Start = Start, Payload = Payload
        });
    }

    internal static ParkPublicationStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresParkPublicationStatements.Instance
        : db.Database.IsSqlite() ? SqliteParkPublicationStatements.Instance
        : throw new NotSupportedException("Park publications have no statements for this database engine.");

    /// <summary>
    /// Marks the root's pending publication ticket <paramref name="id"/> at <paramref name="sequence"/> and
    /// <paramref name="attempts"/> done and kept as consumed. Returns how many rows it kept.
    /// </summary>
    internal abstract Task<int> KeepAsync(KernelDb db, EfStore.WorkerRoot root, string id, long sequence, int attempts,
        CancellationToken token);

    /// <summary>At most two of the root's kept publication tickets.</summary>
    internal abstract Task<List<KeptPublication>> ReadKeptAsync(KernelDb db, EfStore.WorkerRoot root, CancellationToken token);

    /// <summary>
    /// Requeues the kept ticket <paramref name="row"/> under a new sequence with fresh delivery counters. Returns how many rows
    /// it requeued.
    /// </summary>
    internal abstract Task<int> RequeueAsync(KernelDb db, KeptPublication row,
        CancellationToken token);
}
