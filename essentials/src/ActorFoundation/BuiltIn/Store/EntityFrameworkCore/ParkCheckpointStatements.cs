using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of a root's Park checkpoints for one engine (#6350 step 3): the Park opening binder and the pending
/// creator read of a creator Park. A member owns one operation's statements, parameters and result reading. The engines share
/// no statement text here; the SQLite statements stay with the SQLite root runtime.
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
}
