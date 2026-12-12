using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of root cohort groups for one engine (#6350 step 3): the cohort sample query of Park recovery, and
/// the root poll filter with its authored decision arguments. A member owns one operation's statements, parameters and result
/// reading. The engines share the cohort group fragments in <see cref="EfStore"/>; each engine supplies its fence rows, clock,
/// row sources, row ranges, poll filter and decision arguments.
/// </summary>
internal abstract class RootCohortStatements
{
    internal static RootCohortStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootCohortStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootCohortStatements.Instance
        : throw new NotSupportedException("Root cohort groups have no statements for this database engine.");

    /// <summary>
    /// The query that samples, in each fence's partition window, the roots whose released cohort waits on an authored decision:
    /// at most <paramref name="limit"/> candidates a partition, with the cursor for the next sample.
    /// </summary>
    internal abstract FormattableString Candidates(List<CohortFence> windows, int limit);

    /// <summary>The poll arguments <paramref name="args"/> followed by the authored cohort decisions in the engine's form.</summary>
    internal abstract object[] WithDecisions(object[] args, string[] actors, long[] revisions);

    /// <summary>
    /// The filter of the root poll for the bound <paramref name="roots"/> of <paramref name="store"/>, whose authored cohort
    /// clause takes the arguments of <see cref="WithDecisions"/>.
    /// </summary>
    internal abstract string PollFilter(KernelDb db, EfStore store, WorkerRoots roots);
}

/// <summary>
/// The PostgreSQL root cohort statements: fences from <c>unnest</c> arrays, the statement clock, lateral row ranges over
/// <c>"Messages"</c>, the PostgreSQL root poll filter, and decisions as actor and revision arrays.
/// </summary>
internal sealed class PostgresRootCohortStatements : RootCohortStatements
{
    internal static readonly PostgresRootCohortStatements Instance = new();

    private PostgresRootCohortStatements() { }

    internal override FormattableString Candidates(List<CohortFence> windows, int limit) => FormattableStringFactory.Create(
        $"""
        WITH fences AS MATERIALIZED (
            SELECT * FROM unnest({"{0}"}::integer[], {"{1}"}::bigint[], {"{2}"}::bigint[], {"{3}"}::bigint[],
                {"{4}"}::bigint[], {"{5}"}::bigint[], {"{6}"}::bigint[], {"{7}"}::bigint[], {"{8}"}::boolean[])
                AS f("Partition", "Epoch", "Through", "ReadyThrough", "Seen", "Due", "Seq", "ScanSeq", "ScanFirst")
        ), {CohortGroupBounds("\"Messages\"", CohortWaitingWork, "floor(extract(epoch from statement_timestamp()) * 1000)::bigint")},
        picked AS MATERIALIZED (
            SELECT d."Partition", p."Target", p."Seq" FROM by_due d CROSS JOIN LATERAL (
                {CohortSequenceRange("\"Messages\"", CohortWaitingWork)} LIMIT ({"{9}"} + 1)
            ) p
        ), {CohortPage("{9}")}, scanned AS MATERIALIZED (
            SELECT s."Partition", s."Spare", s."Epoch", s."ScanReadyAt", p."Target", p."Seq", p."Due", p."Seen", p."Waiting"
            FROM spare s CROSS JOIN LATERAL (
                {CohortSpareRange("\"Messages\"", CohortWaitingWork)} LIMIT ({"{9}"} + {CohortSpareReadAhead})
            ) p
        ), {CohortOutput("{9}")}
        /* root-cohort-waiting */
        """, windows.Select(fence => fence.Partition).ToArray(), windows.Select(fence => fence.Epoch).ToArray(),
        windows.Select(fence => fence.Through).ToArray(), windows.Select(fence => fence.ReadyThrough).ToArray(),
        windows.Select(fence => fence.Seen).ToArray(), windows.Select(fence => fence.Due).ToArray(), windows.Select(fence => fence.Seq).ToArray(),
        windows.Select(fence => fence.ScanSeq).ToArray(), windows.Select(fence => fence.ScanFirst).ToArray(), limit);

    internal override object[] WithDecisions(object[] args, string[] actors, long[] revisions) => [.. args, actors, revisions];

    internal override string PollFilter(KernelDb db, EfStore store, WorkerRoots roots) =>
        (roots.Discover ? "" : """ AND m."Target" = ANY({4})""") + $"""
             AND m."EventMatch" IS NULL
             {(db.UsesRootOperatorProtocol ? store.PostgresOperatorPollFilter(db) : "")}
             {(db.UsesRootChildren && roots.Discover ? RootChildCascadePollFilter : "")}
             AND (m."InboxScope" = 0 OR (m."InboxScope" IN ({store.RootInputScopes}) AND EXISTS (
                 SELECT 1 FROM "Instances" i JOIN "FoundationRootBirths" life
                     ON life."Actor" = i."Id" AND life."Partition" = i."Partition" AND life."Creation" = 1
                     AND life."Tenant" = i."FoundationTenant" AND life."Reference" = i."FoundationReference"
                 WHERE i."Id" = m."Target" AND i."Partition" = m."Partition" AND NOT i."Retired"
                   {(WithholdsParkInputs(db) ? """AND (i."FoundationParkAt" IS NULL OR m."InboxScope" = -4 AND m."Id" LIKE 'operator/%')"""
                       : db.UsesRootParkOpening && !db.UsesRootParkArrivals ? """AND i."FoundationParkAt" IS NULL"""
                       : ClearsParkInPages(db) ? RootClearingInputFilter : "")}
                   {(db.UsesRootComposedParkRecovery ? $"""
                     AND (i."FoundationParkAt" IS NULL OR m."InboxScope" IN ({ParkInputScopes(db)}) AND (m."ReplyTo" IS NULL OR m."Id" LIKE 'operator/%'))
                     """ : "")}
                   {(db.UsesRootChildren ? "AND " + RootChildParkInputs("m", "i") : "")}
                   {store.RootPollCohortFilter(db)})))
            """;
}

/// <summary>
/// The SQLite root cohort statements: the SQLite root runtime's cohort query and poll filter, and decisions as one JSON list.
/// </summary>
internal sealed class SqliteRootCohortStatements : RootCohortStatements
{
    internal static readonly SqliteRootCohortStatements Instance = new();

    private SqliteRootCohortStatements() { }

    internal override FormattableString Candidates(List<CohortFence> windows, int limit) => SqliteCohortCandidates(windows, limit);

    internal override object[] WithDecisions(object[] args, string[] actors, long[] revisions) =>
        [.. args, SqliteCohortDecisions(actors, revisions)];

    internal override string PollFilter(KernelDb db, EfStore store, WorkerRoots roots) => store.SqlitePollFilter(db);
}
