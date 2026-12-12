using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.RootPublicEventStarts;

namespace Kernel.EntityFramework;

/// <summary>
/// The authored standalone Event statements PostgreSQL and SQLite share: both run the same text, bound to their own source
/// by the caller. Each engine supplies how it holds the publisher scope.
/// </summary>
internal abstract class CommonStandaloneEventStatements : StandaloneEventStatements
{
    /// <summary>The locking clause that holds the publisher scope until the transaction ends, or empty.</summary>
    private protected abstract string LockHost(bool allowsDisabled);

    internal override Task<int> InsertHostAsync(KernelDb db, string? tenant, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationAuthoredStandaloneEventHost" ("Singleton", "Tenant") VALUES (true, {tenant})
            """, token);

    internal override Task<HostSelection> ReadHostAsync(KernelDb db, bool allowsDisabled, Func<FormattableString, FormattableString>? bind,
        CancellationToken token)
    {
        FormattableString query = $"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), authority AS MATERIALIZED (
                SELECT host."Singleton", host."Tenant" FROM source, "FoundationAuthoredStandaloneEventHost" host
                WHERE source."SourceReady" AND host."Singleton" = true /*lock-host*/
            )
            SELECT source."SourceReady", authority."Singleton" AS "Installed", authority."Tenant"
            FROM source LEFT JOIN authority ON true
            """;
        if (LockHost(allowsDisabled) is { Length: > 0 } lockHost)
            query = FormattableStringFactory.Create(query.Format.Replace("/*lock-host*/", lockHost, StringComparison.Ordinal),
                query.GetArguments());
        return db.Database.SqlQuery<HostSelection>(Bind(query, bind)).SingleAsync(token);
    }

    internal override Task<int> InsertTransferAsync(KernelDb db, EfStore.WorkerRoot root, string occurrence, string tenant, string name,
        string? payload, bool escaped, long committed, string fingerprint, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "FoundationAuthoredStandaloneEventTransfers"
                ("Occurrence", "Publisher", "Partition", "EventName", "Payload", "PayloadEscaped", "CommittedAt", "Fingerprint")
            SELECT {occurrence}, b."Reference", b."Partition", {name}, {payload}, {escaped}, {committed}, {fingerprint}
            FROM source, "FoundationRootBirths" b, "FoundationAuthoredStandaloneEventHost" host
            WHERE source."SourceReady" AND host."Singleton" = true AND host."Tenant" = {tenant}
                AND b."Tenant" = {tenant} AND b."Reference" = {root.Reference} AND b."Actor" = {root.Actor}
                AND b."Partition" = {root.Partition} AND b."Creation" = 1 AND b."Fingerprint" = {root.Fingerprint}
            """, bind), token);

    internal override Task<List<Transfer>> ReadTransfersAsync(KernelDb db, long committedAfter, string occurrenceAfter, int pageSize,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<Transfer>(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), page AS MATERIALIZED (
                SELECT "Occurrence", "CommittedAt", CAST(coalesce(octet_length("Payload"), 0) + 2048 AS BIGINT) AS "Bytes"
                FROM "FoundationAuthoredStandaloneEventTransfers" WHERE (SELECT "SourceReady" FROM source)
                    AND ("CommittedAt", "Occurrence") > ({committedAfter}, {occurrenceAfter})
                ORDER BY "CommittedAt", "Occurrence" LIMIT {pageSize}
            ), budget AS (
                SELECT "Occurrence", row_number() OVER ordered AS "Position", sum("Bytes") OVER ordered AS "Bytes"
                FROM page WINDOW ordered AS (ORDER BY "CommittedAt", "Occurrence" ROWS UNBOUNDED PRECEDING)
            )
            SELECT e.* FROM budget JOIN "FoundationAuthoredStandaloneEventTransfers" e USING ("Occurrence")
            WHERE budget."Position" = 1 OR budget."Bytes" <= {FoundationMetadataLimits.MessageContentBytes}
            ORDER BY e."CommittedAt", e."Occurrence"
            """, bind)).ToListAsync(token);

    internal override Task<int> DeleteTransferAsync(KernelDb db, string occurrence, string fingerprint, string tenant,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            DELETE FROM "FoundationAuthoredStandaloneEventTransfers"
            WHERE "Occurrence" = {occurrence} AND "Fingerprint" = {fingerprint} AND (SELECT "SourceReady" FROM source)
                AND EXISTS (SELECT 1 FROM "FoundationAuthoredStandaloneEventHost"
                    WHERE "Singleton" = true AND "Tenant" = {tenant})
            """, bind), token);
}

/// <summary>
/// The PostgreSQL authored standalone Event statements: the shared text, and the publisher scope held with FOR SHARE when the
/// store may disable the relay.
/// </summary>
internal sealed class PostgresStandaloneEventStatements : CommonStandaloneEventStatements
{
    internal static readonly PostgresStandaloneEventStatements Instance = new();

    private PostgresStandaloneEventStatements() { }

    private protected override string LockHost(bool allowsDisabled) => allowsDisabled ? "FOR SHARE OF host" : "";
}

/// <summary>
/// The SQLite authored standalone Event statements: the shared text, with the publisher scope held by the write transaction.
/// </summary>
internal sealed class SqliteStandaloneEventStatements : CommonStandaloneEventStatements
{
    internal static readonly SqliteStandaloneEventStatements Instance = new();

    private SqliteStandaloneEventStatements() { }

    private protected override string LockHost(bool allowsDisabled) => "";
}
