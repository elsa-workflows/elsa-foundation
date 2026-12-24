using System.Data;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The root Playback reads for one engine (#6350 step 3): the read snapshot of a Playback page and the
/// scoped observation join. The engines share the Playback statements in <see cref="EfStore"/>.
/// </summary>
internal abstract class RootPlaybackStatements
{
    internal static RootPlaybackStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootPlaybackStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootPlaybackStatements.Instance
        : throw new NotSupportedException("Root Playback reads have no statements for this database engine.");

    /// <summary>
    /// Runs <paramref name="read"/> in one read snapshot, passing it the read time.
    /// </summary>
    internal abstract Task<ActorPlaybackPage?> ReadPageAsync(KernelDb db, Func<long, Task<ActorPlaybackPage?>> read,
        CancellationToken token);

    /// <summary>The join from a scope <c>member</c> to its exact Playback observation <c>p</c>.</summary>
    internal abstract string ScopedObservation { get; }
}

/// <summary>
/// The PostgreSQL root Playback reads: one repeatable read snapshot.
/// </summary>
internal sealed class PostgresRootPlaybackStatements : RootPlaybackStatements
{
    internal static readonly PostgresRootPlaybackStatements Instance = new();

    private PostgresRootPlaybackStatements() { }

    // A scoped rank reads only the indexed window and its neighbors. Keep each PostgreSQL observation
    // lookup correlated to one unique sequence, so the planner cannot pull the entire actor's prefix.
    internal override string ScopedObservation { get; } = $"""
        CROSS JOIN LATERAL (
            SELECT p."Activity", p."Revision", p."CommitOrdinal", p."Observation", p."RecordedAt"
            FROM "{PlaybackName}" p WHERE {ExactPlaybackObservation}
            LIMIT 1
        ) p
        """;

    internal override async Task<ActorPlaybackPage?> ReadPageAsync(KernelDb db, Func<long, Task<ActorPlaybackPage?>> read,
        CancellationToken token)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        await RequireStoreVersionsAsync(db, token);
        var readAt = await db.Database.SqlQueryRaw<long>($"""SELECT {PostgresJournalClock} AS "Value" """).SingleAsync(token);
        var page = await read(readAt);
        await snapshot.CommitAsync(token);
        return page;
    }
}

/// <summary>The SQLite root Playback reads: one pinned WAL snapshot.</summary>
internal sealed class SqliteRootPlaybackStatements : RootPlaybackStatements
{
    internal static readonly SqliteRootPlaybackStatements Instance = new();

    private SqliteRootPlaybackStatements() { }

    internal override string ScopedObservation { get; } = $"""
        JOIN "{PlaybackName}" p ON {ExactPlaybackObservation}
        """;

    internal override Task<ActorPlaybackPage?> ReadPageAsync(KernelDb db, Func<long, Task<ActorPlaybackPage?>> read,
        CancellationToken token) => ReadSqliteRootSnapshotAsync(db, read, token);
}
