using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of root cohort groups for one engine (#6350 step 3): the cohort sample query of Park recovery and
/// the poll's authored decision arguments. A member owns one operation's statements, parameters and result reading. The engines
/// share the cohort group fragments in <see cref="EfStore"/>; each engine supplies its fence rows, clock, row sources, row
/// ranges and decision arguments.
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
}

/// <summary>
/// The PostgreSQL root cohort statements: fences from <c>unnest</c> arrays, the statement clock, lateral row ranges over
/// <c>"Messages"</c>, and decisions as actor and revision arrays.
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
}

/// <summary>The SQLite root cohort statements: the SQLite root runtime's cohort query, and decisions as one JSON list.</summary>
internal sealed class SqliteRootCohortStatements : RootCohortStatements
{
    internal static readonly SqliteRootCohortStatements Instance = new();

    private SqliteRootCohortStatements() { }

    internal override FormattableString Candidates(List<CohortFence> windows, int limit) => SqliteCohortCandidates(windows, limit);

    internal override object[] WithDecisions(object[] args, string[] actors, long[] revisions) =>
        [.. args, SqliteCohortDecisions(actors, revisions)];
}
