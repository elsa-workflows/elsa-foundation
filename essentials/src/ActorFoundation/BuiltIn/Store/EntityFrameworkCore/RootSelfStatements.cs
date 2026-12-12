using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of a root's private self-sends and timers for one engine (#6350 step 3): the issuer key and its
/// private inbox, the timed job inputs and their clock, the terminal self cleanup, timer rearms, and the Park timer quote. A
/// member owns one operation's statements, parameters and result reading.
/// </summary>
internal abstract class RootSelfStatements
{
    internal sealed record TerminalSelfRow(string Id, string Kind, long Due, string Header);
    internal sealed record PriorTimer(bool Fits, string? Id, long? Seq, string? Kind, string? Payload,
        string? Sender, string? Start, long? Due, long? KeepUntil, string? ReplyTo, long? JobGeneration);
    internal sealed record QuotedParkTimer(bool Fits, string? Id, long? Seq, short? KeptBy, long? Bytes, string? Kind, string? Payload,
        string? Sender, string? Start, long? Due, long? KeepUntil, string? ReplyTo, long? JobGeneration);

    internal static RootSelfStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootSelfStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootSelfStatements.Instance
        : throw new NotSupportedException("Root self-sends have no statements for this database engine.");

    /// <summary>
    /// Reads the root issuer key that self handles derive from, after the engine's store format check. PostgreSQL first installs
    /// its private inbox view and insert trigger through <paramref name="create"/> where the store format allows it.
    /// </summary>
    internal abstract Task<byte[]> ReadIssuerKeyAsync(KernelDb db, Func<KernelDb> create, CancellationToken token);

    /// <summary>The relation that reads a self row with its private content, which an ordinary root with self-sends polls.</summary>
    internal abstract string PrivateInbox { get; }

    /// <summary>The database clock in Unix milliseconds that publishes a timed job's result.</summary>
    internal abstract Task<long> ReadTimedJobClockAsync(KernelDb db, CancellationToken token);

    /// <summary>Whether the database clock has reached <paramref name="deadline"/>.</summary>
    internal abstract Task<bool> IsDueAsync(KernelDb db, long deadline, CancellationToken token);

    /// <summary>The actor's pending timed job inputs <paramref name="ids"/> in sequence order, held until the transaction ends.</summary>
    internal abstract Task<List<MessageEntity>> ReadTimedInputsAsync(KernelDb db, CreationAddress actor, string[] ids,
        CancellationToken token);

    /// <summary>Deletes the actor's pending timed job inputs <paramref name="ids"/>. Returns how many it deleted.</summary>
    internal abstract Task<int> DeleteTimedInputsAsync(KernelDb db, CreationAddress actor, string[] ids, CancellationToken token);

    /// <summary>
    /// The next page of the actor's unkept timers, and with <paramref name="includeImmediate"/> its immediate self-sends, after
    /// <paramref name="cursor"/> and before <paramref name="end"/>, with each payload's signed header line. The page is held
    /// until the transaction ends.
    /// </summary>
    internal abstract Task<List<TerminalSelfRow>> ReadTerminalSelfAsync(KernelDb db, string actor, int partition, string cursor,
        string end, bool includeImmediate, int pageSize, CancellationToken token);

    /// <summary>Deletes the actor's unkept self rows <paramref name="ids"/>. Returns how many it deleted.</summary>
    internal abstract Task<int> DeleteSelfAsync(KernelDb db, string actor, int partition, IReadOnlyList<string> ids,
        CancellationToken token);

    /// <summary>
    /// The actor's self rows <paramref name="ids"/> with whether all are done, unkept timers within the restore budget, and their
    /// bodies when they fit. With <paramref name="lockRows"/> the bodies are held until the transaction ends.
    /// </summary>
    internal abstract Task<List<PriorTimer>> ReadDoneTimersAsync(KernelDb db, string actor, int partition, string[] ids,
        bool lockRows, CancellationToken token);

    /// <summary>Deletes the actor's done, unkept timers <paramref name="ids"/>. Returns how many it deleted.</summary>
    internal abstract Task<int> DeleteDoneTimersAsync(KernelDb db, string actor, int partition, string[] ids, CancellationToken token);

    /// <summary>
    /// Enqueues the rearmed timer <paramref name="wires"/> with <paramref name="ids"/> in order, after
    /// <paramref name="priorSequence"/> where the engine writes sequences itself. Returns how many it wrote.
    /// </summary>
    internal abstract Task<int> InsertRearmsAsync(KernelDb db, string actor, int partition, string[] ids, Message[] wires,
        long priorSequence, CancellationToken token);

    /// <summary>
    /// The actor's live or Park-retained timers with whether they fit the restore budget, and their bodies when they do. With
    /// <paramref name="lockRows"/> the bodies are held until the transaction ends.
    /// </summary>
    internal abstract Task<List<QuotedParkTimer>> ReadParkTimersAsync(KernelDb db, string actor, int partition, bool lockRows,
        CancellationToken token);
}
