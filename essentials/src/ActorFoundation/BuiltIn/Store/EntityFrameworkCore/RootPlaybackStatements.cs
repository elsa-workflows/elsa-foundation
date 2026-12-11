using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The root Playback reads for one engine (#6350 step 3): the read snapshot of a Playback page, its data statements and the
/// scoped observation join. The engines share the Playback statements in <see cref="EfStore"/>.
/// </summary>
internal abstract class RootPlaybackStatements
{
    internal static RootPlaybackStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootPlaybackStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootPlaybackStatements.Instance
        : throw new NotSupportedException("Root Playback reads have no statements for this database engine.");

    /// <summary>
    /// Runs <paramref name="read"/> in one read snapshot with the physical source stamp its data statements check (null when
    /// the engine pins none) and the read time.
    /// </summary>
    internal abstract Task<ActorPlaybackPage?> ReadPageAsync(KernelDb db, Func<string?, long, Task<ActorPlaybackPage?>> read,
        CancellationToken token);

    /// <summary>The rows of one Playback data statement, checked against the pinned <paramref name="source"/> when there is one.</summary>
    internal abstract Task<T[]> ReadRowsAsync<T>(KernelDb db, FormattableString query, string? source, CancellationToken token)
        where T : class;

    /// <summary>The join from a scope <c>member</c> to its exact Playback observation <c>p</c>.</summary>
    internal abstract string ScopedObservation { get; }

    /// <summary>
    /// Whether <paramref name="error"/> says a relation, column or schema a Playback data statement names no longer resolves,
    /// so the pinned physical source changed.
    /// </summary>
    internal abstract bool IsChangedSource(Exception error);
}

/// <summary>
/// The PostgreSQL root Playback reads: a repeatable read snapshot whose data statements each check the pinned relation
/// identities.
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

    private static string PostgresPlaybackSource(bool descendants) => $"""
        pg_catalog.concat_ws('/', {PostgresPlaybackSourceRelations}{(descendants
            ? $", pg_catalog.to_regclass('\"{PlaybackScopesName}\"')::oid" : "")})
        """;

    private const string PostgresPlaybackSourceRelations = """
        pg_catalog.to_regclass('"KernelStoreVersions"')::oid,
            pg_catalog.to_regclass('"FoundationRootBirths"')::oid, pg_catalog.to_regclass('"Instances"')::oid,
            pg_catalog.to_regclass('"FoundationSequencedJournal"')::oid, pg_catalog.to_regclass('"FoundationJournalPlayback"')::oid,
            pg_catalog.to_regclass('"FoundationJournalPlaybackInvalid"')::oid
        """;

    internal override async Task<ActorPlaybackPage?> ReadPageAsync(KernelDb db, Func<string?, long, Task<ActorPlaybackPage?>> read,
        CancellationToken token)
    {
        var physicalSource = PostgresPlaybackSource(db.UsesRootPlaybackDescendants);
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var marker = await RootAdmissionStatements.For(db).PinPlaybackSourcesAsync(db, token);
        var stamp = FormattableStringFactory.Create($$"""
            SELECT CASE WHEN marker.tableoid = {0}::oid THEN {{physicalSource}} END AS "Stamp"
            FROM "KernelStoreVersions" marker WHERE marker."Id" = {1}
            """, marker, StoreVersionEntity.MarkerId);
        var source = (await db.Database.SqlQuery<PlaybackSource>(stamp).SingleOrDefaultAsync(token))?.Stamp
            ?? throw new StoreFormatException("The playback read changed its physical source.");
        var readAt = await db.Database.SqlQueryRaw<long>($"""SELECT {PostgresJournalClock} AS "Value" """).SingleAsync(token);
        var page = await read(source, readAt);
        await snapshot.CommitAsync(token);
        return page;
    }

    internal override async Task<T[]> ReadRowsAsync<T>(KernelDb db, FormattableString query, string? source, CancellationToken token)
    {
        var physicalSource = PostgresPlaybackSource(db.UsesRootPlaybackDescendants);
        if (source is null) return await db.Database.SqlQuery<T>(query).ToArrayAsync(token);
        // Every data statement checks the pinned identities. A schema rename can change
        // unqualified name resolution even while the transaction still holds table locks.
        var sourceParameter = "{" + query.ArgumentCount.ToString(CultureInfo.InvariantCulture) + "}";
        var guard = FormattableStringFactory.Create($$"""
            WITH physical AS MATERIALIZED (
                SELECT {{physicalSource}} = {{sourceParameter}} AS "Matches"
            )
            SELECT CASE WHEN physical."Matches" THEN (
                SELECT COALESCE(pg_catalog.json_agg(hit), '[]'::json)::text FROM ({{query.Format}}) hit
            ) END AS "Value" FROM physical
            """, [.. query.GetArguments(), source]);
        var payload = await db.Database.SqlQuery<string?>(guard).SingleAsync(token);
        return payload is null ? throw new StoreFormatException("The playback read changed its physical source.")
            : JsonSerializer.Deserialize<T[]>(payload) ?? throw new StoreFormatException("The playback read returned invalid data.");
    }

    internal override bool IsChangedSource(Exception error) => error is PostgresException { SqlState: "42P01" or "42703" or "3F000" };
}

/// <summary>The SQLite root Playback reads: one pinned WAL snapshot whose data statements run as they are.</summary>
internal sealed class SqliteRootPlaybackStatements : RootPlaybackStatements
{
    internal static readonly SqliteRootPlaybackStatements Instance = new();

    private SqliteRootPlaybackStatements() { }

    internal override string ScopedObservation { get; } = $"""
        JOIN "{PlaybackName}" p ON {ExactPlaybackObservation}
        """;

    internal override Task<ActorPlaybackPage?> ReadPageAsync(KernelDb db, Func<string?, long, Task<ActorPlaybackPage?>> read,
        CancellationToken token) => ReadSqliteRootSnapshotAsync(db, asOf => read(null, asOf), token);

    internal override Task<T[]> ReadRowsAsync<T>(KernelDb db, FormattableString query, string? source, CancellationToken token) =>
        db.Database.SqlQuery<T>(query).ToArrayAsync(token);

    internal override bool IsChangedSource(Exception error) => false;
}
