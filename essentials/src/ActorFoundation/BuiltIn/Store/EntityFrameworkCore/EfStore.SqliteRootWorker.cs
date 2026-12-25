using Kernel.Foundation.Hosting;
using System.Runtime.CompilerServices;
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

    internal static FormattableString UseSqliteRootClock(FormattableString sql) =>
        FormattableStringFactory.Create(
            sql.Format.Replace("/*sqlite-root-clock*/", SqliteCommitDialect.MillisecondClock, StringComparison.Ordinal), sql.GetArguments());
}
