using Kernel.Foundation.Hosting;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private void RequireQualifiedRootWriter()
    {
        using var db = create();
        if (Engine is null && postgres && OwnedCommit) return;
        if (Engine is not null || !(db.Database.IsSqlite() || postgres) || !OwnedCommit)
            throw new NotSupportedException("Qualified checkpoints require PostgreSQL or the owned SQLite root writer.");
    }

    internal WorkerRoots BindSqliteWorkerNode(Func<Contract.ActorHeader, bool>? withholds = null)
    {
        using var db = create();
        if (!db.Database.IsSqlite() || postgres || Engine is not null || !OwnedSetsAvailable)
            throw new NotSupportedException("A SQLite root node requires the shipped context and owned commits.");
        // Ended roots settle their physical FIFO without a model, including actors that withhold by header alone.
        return InstallWorkerScope(new(null, [], discover: true) { AuthoredWithholds = withholds, SettlesEndedMailbox = true });
    }

    // The discovered birth join already limits creators to their exact tenant/reference envelope.
    private static string SqliteRootPollScope(bool authoredCohort)
    {
        var withheld = authoredCohort ? $"""
            OR (m."InboxScope" = {InboxKey.FoundationOccurrenceScope} AND m."Id" >= 'operator/' AND m."Id" < 'operator0' AND {SqliteCohortDecision})
            """ : "";
        return $"""
        AND m."EventMatch" IS NULL AND (m."InboxScope" = 0 OR (
            m."InboxScope" IN ({RootTimedJobScope}, {InboxKey.FoundationOccurrenceScope}/*root-self-scope*/) AND EXISTS (
                SELECT 1 FROM "elsa_engine_actor" i
                WHERE i."Id" = m."Target" AND i."Partition" = m."Partition"
                    AND i."Reference" = b."Reference" AND i."Tenant" = b."Tenant"
                    AND NOT i."Retired" AND (i."ParkAt" IS NULL OR
                        m."InboxScope" = {InboxKey.FoundationOccurrenceScope} AND m."Id" >= 'operator/' AND m."Id" < 'operator0'
                        OR (m."InboxScope" IN (/*park-input-scopes*/) AND i."ParkClearing" IS NULL AND m."ReplyTo" IS NULL))
                    AND (i."ParkAt" IS NOT NULL {withheld} OR {NoEarlierReleasedCohort}) /*root-child-visible*/)))
        /*root-child-ledger*/
        """;
    }

    internal static Task<bool> SqliteHeldOperatorCapacityReachedAsync(KernelDb db, string actor, int partition, int limit, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "elsa_engine_message" WHERE "Target" = {actor} AND "Partition" = {partition}
                AND "InboxScope" = {InboxKey.FoundationOccurrenceScope} AND NOT "Done" AND "ReplyTo" IS NOT NULL
                AND "Id" >= 'operator/' AND "Id" < 'operator0' LIMIT 1 OFFSET {limit - 1}) AS "Value"
            """).SingleAsync(token);

    private async Task<IReadOnlyList<InstanceRow>> LoadSqliteWorkerRootsAsync(KernelDb db, WorkerRoots scope,
        IReadOnlyCollection<string> ids, CancellationToken token)
    {
        await db.Database.OpenConnectionAsync(token);
        await RequireSqliteOperationalFormatAsync(db, token);
        var actors = ids.Distinct(StringComparer.Ordinal).ToArray();
        if (actors.Length == 0) return [];
        // One bounded lookup ties each requested birth to that life's checkpoint. A pending or retired life
        // still has its birth and returns no checkpoint.
        var rows = await db.Database.SqlQuery<WorkerRootLoad>(UseSqliteRootClock($"""
            SELECT b."Tenant", b."Reference", b."Actor", b."Partition", b."Fingerprint",
                i."Id", b."Creation", i."State", i."StateWire" AS "Wire", i."StateVersion", i."Revision",
                i."Header", i."History", i."Status", i."Suspended",
                i."TerminalRevision", i."TerminalAt",
                /*sqlite-root-clock*/ AS "AsOf", i."Jobs", i."NextJobGeneration", i."Fault", i."ParkAt",
                i."Parent", i."Children"
            FROM json_each({Json.Write(actors)}) request
            JOIN "elsa_engine_root" b ON b."Actor" = request.value AND b."Creation" = 1
            LEFT JOIN "elsa_engine_actor" i ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                AND i."Reference" = b."Reference" AND i."Tenant" = b."Tenant" AND NOT i."Retired"
            ORDER BY request.key
            """)).ToListAsync(token);
        return MaterializeWorkerRoots(scope, rows);
    }

    // The worker's pending creator read, on a context of its own (RootWorkerStatements).
    private async Task<Message?> ReadWorkerPendingCreatorAsync(string tenant, string reference, CancellationToken token)
    {
        await using var db = create();
        return await RootWorkerStatements.For(db).ReadPendingCreatorAsync(db, tenant, reference, token);
    }

    internal static async Task<Message?> ReadSqlitePendingCreatorAsync(KernelDb db, string tenant, string reference,
        CancellationToken token)
    {
        await RequireSqliteOperationalFormatAsync(db, token);
        var row = await db.Messages.FromSqlInterpolated($"""
            SELECT m.* FROM "elsa_engine_message" m JOIN "elsa_engine_root" b
                ON b."Creator" = m."Id" AND b."Actor" = m."Target" AND b."Partition" = m."Partition"
            WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND b."Creation" = 1
                AND m."InboxScope" = 0 AND NOT m."Done" AND m."KeepUntil" IS NULL AND m."EventMatch" IS NULL
            """).AsNoTracking().SingleOrDefaultAsync(token);
        return row is null ? null : DecodeSqliteCreator(row, true);
    }

    internal static Message DecodeSqliteCreator(MessageEntity row, bool children)
    {
        if (row.ReplyTo is not null && (row.Due != 0 ||
            ReplyTo.Parse(row.ReplyTo) is not { Node.Length: > 0, Request.Length: > 0, Deadline: > 0 }))
            throw new StoreException(Failure.Definite, "Invalid SQLite held creator reply route.");
        return PostgresRootAdmission.DecodeCreator(row, children);
    }

    internal static FormattableString UseSqliteRootClock(FormattableString sql) =>
        FormattableStringFactory.Create(
            sql.Format.Replace("/*sqlite-root-clock*/", SqliteCommitDialect.MillisecondClock, StringComparison.Ordinal), sql.GetArguments());
}
