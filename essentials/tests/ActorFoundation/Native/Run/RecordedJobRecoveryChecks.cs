using Kernel.Durable;
using Kernel.EntityFramework;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kernel.Native.Run;

internal static class RecordedJobRecoveryChecks
{
    private sealed record Pins(string? Registry, string? Result, string? Live);

    // Recover reads the recorded result by the identity its Park pinned.
    internal static async Task AssertPinnedResultAsync(KernelDb db, EfStore.RootImage park, Action<bool, string> check,
        CancellationToken token)
    {
        var actor = park.Actor.Id;
        var partition = new InstanceRef(actor).Partition;
        check(await ReadAsync(db, actor, partition, token) is { ConsumedId: not null, Live: null }, "Recover finds the pinned consumed result");
        await using var write = await db.Database.BeginTransactionAsync(token);
        check(await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Messages" SET "Id" = 'other-recorded-result'
            WHERE "Target" = {actor} AND "Partition" = {partition} AND "InboxScope" = {EfStore.RootTimedJobScope}
                AND "Kind" = {Kinds.JobFinished} AND "Done"
            """, token) == 1 && await ReadAsync(db, actor, partition, token) is null,
            "Recover refuses a kept result with another identity, although its job generation is the same");
        await write.RollbackAsync(token);
    }

    // Recover accepts the live timed rows only as the Park recorded them.
    internal static async Task AssertPinnedLiveJobAsync(KernelDb db, EfStore.RootImage park, bool published, Action<bool, string> check,
        CancellationToken token)
    {
        var actor = park.Actor.Id;
        var partition = new InstanceRef(actor).Partition;
        var kind = published ? Kinds.JobFinished : Kinds.Job;
        check(await ReadAsync(db, actor, partition, token) is { Live: not null, ConsumedId: null }, "Recover finds the pinned live job");
        await RefusedAsync($"""
            UPDATE "Messages" SET "Id" = 'different-pending-job'
            WHERE "Target" = {actor} AND "Partition" = {partition} AND "InboxScope" = {EfStore.RootTimedJobScope} AND "Kind" = {kind}
            """, "with another storage identity");
        await RefusedAsync($"""
            UPDATE "Messages" SET "Target" = 'different-target'
            WHERE "Target" = {actor} AND "Partition" = {partition} AND "InboxScope" = {EfStore.RootTimedJobScope} AND "Kind" = {kind}
            """, "that belongs to another run");
        await RefusedAsync($"""
            UPDATE "Messages" SET "Done" = {true}
            WHERE "Target" = {actor} AND "Partition" = {partition} AND "InboxScope" = {EfStore.RootTimedJobScope} AND "Kind" = {kind}
            """, "that is already done");
        await RefusedAsync($"""DELETE FROM "FoundationProtectedTimedJobs" WHERE "Actor" = {actor}""", "without its protected reference");

        async Task RefusedAsync(FormattableString change, string description)
        {
            await using var write = await db.Database.BeginTransactionAsync(token);
            // SQLite checks this foreign key at commit; PostgreSQL defers it too.
            check(await db.Database.ExecuteSqlInterpolatedAsync(change, token) > 0 && await ReadAsync(db, actor, partition, token) is null,
                "Recover refuses a live timed row " + description);
            await write.RollbackAsync(token);
        }
    }

    private static async Task<EfStore.RecoverableRootJob?> ReadAsync(KernelDb db, string actor, int partition, CancellationToken token)
    {
        var pins = await db.Database.SqlQuery<Pins>($"""
            SELECT "Jobs" AS "Registry", "FoundationParkJobResult" AS "Result", "FoundationParkLiveJob" AS "Live"
            FROM "Instances" WHERE "Id" = {actor} AND "Partition" = {partition}
            """).SingleAsync(token);
        return await EfStore.ReadRecoverableRootJobAsync(db, actor, partition, pins.Registry, pins.Result, pins.Live, token);
    }

    internal static async Task AssertOrdinaryCheckpointRetainsJobAsync(KernelDb db, EfStore.RootImage root, bool published,
        Action<bool, string> check, CancellationToken token)
    {
        var actor = root.Actor.Id;
        var partition = new InstanceRef(actor).Partition;
        var kind = published ? Kinds.JobFinished : Kinds.JobDeadline;
        await using var write = await db.Database.BeginTransactionAsync(token);
        check(await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Messages" WHERE "Target" = {actor} AND "Partition" = {partition}
                AND "InboxScope" = {EfStore.RootTimedJobScope} AND "Kind" = {kind}
            """, token) == 1, "the ordinary checkpoint fixture omits one protected timed row");
        check(await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Instances" SET "Revision" = "Revision" + 1, "FoundationWriteRevision" = "Revision" + 1
            WHERE "Id" = {actor} AND "Partition" = {partition} AND "Revision" = {root.Revision}
            """, token) == 1, "the unrelated checkpoint leaves the job registration unchanged");
        await ExpectMissingReferenceAsync(() => write.CommitAsync(token), check,
            "an ordinary checkpoint cannot release the outstanding timed reference");
    }

    private static async Task ExpectMissingReferenceAsync(Func<Task> commit, Action<bool, string> check, string description)
    {
        var blocked = false;
        try { await commit(); }
        catch (PostgresException error) when (error.SqlState == "23503") { blocked = true; }
        catch (SqliteException error) when (error.SqliteExtendedErrorCode == 787) { blocked = true; }
        check(blocked, description);
    }
}
