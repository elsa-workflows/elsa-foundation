using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>What a recovery reads of a parked workflow, and how a recovery and a termination write it, on one database.</summary>
internal abstract class ParkCheckpointStatements
{
    internal static ParkCheckpointStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresParkCheckpointStatements.Instance
        : db.Database.IsSqlite() ? SqliteParkCheckpointStatements.Instance
        : throw new NotSupportedException("Park checkpoints have no statements for this database engine.");

    /// <summary>
    /// The root's Park mark, outstanding work, pending residue, clearing and Park job pins, or null for a retired or missing root.
    /// <paramref name="endsAttachedChild"/> leaves out the work an attached child's end settles.
    /// </summary>
    internal abstract Task<ParkMarkRow?> ReadParkMarkAsync(KernelDb db, string actor, int partition, bool endsAttachedChild,
        CancellationToken token);

    /// <summary>
    /// The kept rows a Park command is decided on: for <paramref name="recover"/> the quoted recovery rows and whether the
    /// arrivals fit one page, otherwise the kept set, read a page at a time while <paramref name="clear"/>.
    /// <paramref name="omitsPinnedJob"/> leaves out a pinned job result the engine keeps as a row.
    /// </summary>
    internal abstract Task<(bool Fits, List<KeptRow> Kept)> ReadKeptFactsAsync(KernelDb db, string actor, int partition, bool recover,
        bool clear, bool omitsPinnedJob, CancellationToken token);

    /// <summary>
    /// The root's kept rows in Seq order with their digests and stored sizes, at most <paramref name="limit"/>, locked until the
    /// transaction ends when <paramref name="lockRows"/>.
    /// </summary>
    internal abstract Task<List<KeptRow>> ReadKeptAsync(KernelDb db, string actor, int partition, bool lockRows, CancellationToken token,
        int limit = int.MaxValue);

    /// <summary>
    /// Binds a Recover, or its refusal, in the turn's transaction against the Park facts it was decided on. False rolls the turn
    /// back.
    /// </summary>
    internal abstract Task<bool> BindRecoverAsync(KernelDb db, RootParkRecover turn, CancellationToken token);

    /// <summary>
    /// Binds a parked Terminate or Delete in the turn's transaction: clears the next page of kept rows and ends the root or
    /// advances its clearing. False rolls the turn back.
    /// </summary>
    internal abstract Task<bool> BindParkedTerminateAsync(KernelDb db, RootParkedTerminate terminate, CancellationToken token);
}

/// <summary>The PostgreSQL Park checkpoint statements: row locks, array parameters and the server clock.</summary>
internal sealed partial class PostgresParkCheckpointStatements : ParkCheckpointStatements
{
    internal static readonly PostgresParkCheckpointStatements Instance = new();

    private PostgresParkCheckpointStatements() { }
}

/// <summary>The SQLite Park checkpoint statements: the SQLite root runtime's own binders and reads.</summary>
internal sealed class SqliteParkCheckpointStatements : ParkCheckpointStatements
{
    internal static readonly SqliteParkCheckpointStatements Instance = new();

    private SqliteParkCheckpointStatements() { }

    internal override Task<ParkMarkRow?> ReadParkMarkAsync(KernelDb db, string actor, int partition, bool endsAttachedChild,
        CancellationToken token) =>
        ReadSqliteParkMarkAsync(db, actor, partition, token, endsAttachedChild);

    internal override async Task<(bool Fits, List<KeptRow> Kept)> ReadKeptFactsAsync(KernelDb db, string actor, int partition,
        bool recover, bool clear, bool omitsPinnedJob, CancellationToken token) =>
        (true, (recover
            ? await ReadSqliteRecoveryRowsAsync(db, actor, partition, null, token)
            : await ReadSqliteKeptAsync(db, actor, partition, !clear, token, omitsPinnedJob))
            .Select(row => row.Facts).ToList());

    // The SQLite root runtime reads its kept rows with ReadSqliteKeptAsync.
    internal override Task<List<KeptRow>> ReadKeptAsync(KernelDb db, string actor, int partition, bool lockRows, CancellationToken token,
        int limit = int.MaxValue) =>
        throw new NotSupportedException("The kept row read requires PostgreSQL.");

    internal override Task<bool> BindRecoverAsync(KernelDb db, RootParkRecover turn, CancellationToken token) =>
        BindSqliteRootRecoverAsync(db, turn, token);

    internal override Task<bool> BindParkedTerminateAsync(KernelDb db, RootParkedTerminate terminate, CancellationToken token) =>
        BindSqliteParkedTerminateAsync(db, terminate, token);
}
