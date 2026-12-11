using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of a root's Park checkpoints for one engine (#6350 step 3): the Park opening binder and the pending
/// creator read of a creator Park; the Park facts reads and the Recover binder of Park recovery; the outcome prefix rendering
/// and the refusal and Terminate binders of parked operators. A member owns one operation's statements, parameters and result
/// reading. The engines share no statement text here; the SQLite statements stay with the SQLite root runtime.
/// </summary>
internal abstract class ParkCheckpointStatements
{
    internal static ParkCheckpointStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresParkCheckpointStatements.Instance
        : db.Database.IsSqlite() ? SqliteParkCheckpointStatements.Instance
        : throw new NotSupportedException("Park checkpoints have no statements for this database engine.");

    /// <summary>
    /// Binds a Park opening, or a keep on an open Park, in the turn's transaction: writes the Park mark and keeps the dispatched
    /// inputs at the expected revision. False rolls the turn back.
    /// </summary>
    internal abstract Task<bool> BindOpeningAsync(KernelDb db, RootParkOpening park, CancellationToken token);

    /// <summary>The creator message of a root that is still pending, read in its own operation on <paramref name="db"/>, or null.</summary>
    internal abstract Task<Message?> ReadPendingCreatorAsync(KernelDb db, string tenant, string reference, CancellationToken token);

    /// <summary>The size a kept private input's self content adds to the row's stored bytes, where the engine stores it apart.</summary>
    internal abstract string SelfContentBytes { get; }

    /// <summary>The relation that holds the root's private self rows.</summary>
    internal abstract string PrivateInbox { get; }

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

    /// <summary>Renders the journal outcome prefix tests of <paramref name="query"/> as the engine matches them.</summary>
    internal abstract string WithOutcomePrefixes(string query);

    /// <summary>
    /// Binds a parked operator's refusal in the turn's transaction: settles the command at the next revision and, for a protected
    /// Delete's last page, schedules its retry or stops its clearing. False rolls the turn back.
    /// </summary>
    internal abstract Task<bool> BindParkedRefusalAsync(KernelDb db, RootParkedRefusal refusal, CancellationToken token);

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

    internal override async Task<Message?> ReadPendingCreatorAsync(KernelDb db, string tenant, string reference,
        CancellationToken token)
    {
        await using var pinned = await BeginPinnedRootOperationAsync(db, token);
        return await PostgresRootAdmission.ReadPendingCreatorAsync(db, tenant, reference, token);
    }
}

/// <summary>The SQLite Park checkpoint statements: the SQLite root runtime's own binders and reads.</summary>
internal sealed class SqliteParkCheckpointStatements : ParkCheckpointStatements
{
    internal static readonly SqliteParkCheckpointStatements Instance = new();

    private SqliteParkCheckpointStatements() { }

    internal override Task<bool> BindOpeningAsync(KernelDb db, RootParkOpening park, CancellationToken token) =>
        BindSqliteParkOpeningAsync(db, park, token);

    internal override Task<Message?> ReadPendingCreatorAsync(KernelDb db, string tenant, string reference, CancellationToken token) =>
        ReadSqlitePendingCreatorAsync(db, tenant, reference, token);

    internal override string SelfContentBytes => "";

    internal override string PrivateInbox => "\"Messages\"";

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

    internal override string WithOutcomePrefixes(string query) =>
        RenderSqliteOutcomePrefixes(query).Replace("GLOB '{", "GLOB '{{", StringComparison.Ordinal);

    internal override Task<bool> BindParkedRefusalAsync(KernelDb db, RootParkedRefusal refusal, CancellationToken token) =>
        BindSqliteParkedRefusalAsync(db, refusal, token);

    internal override Task<bool> BindParkedTerminateAsync(KernelDb db, RootParkedTerminate terminate, CancellationToken token) =>
        BindSqliteParkedTerminateAsync(db, terminate, token);
}
