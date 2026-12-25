using Kernel.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

/// <summary>The retention sweep of one store: which ended runs a page deletes, and what it leaves behind.</summary>
internal sealed class RetentionSweepChecks(Contract.IActorRetentionPolicies policies, Contract.IActorType actor, Contract.BoundScope scope,
    Func<KernelDb> open, CancellationToken token)
{
    // What keeps an ended run. Each entry puts it there and takes it away again.
    private static readonly (string Leftover, string Plant, string Remove)[] Leftovers =
    [
        ("jobs", """UPDATE "elsa_engine_actor" SET "Jobs" = '[]' WHERE "Id" = {0}""",
            """UPDATE "elsa_engine_actor" SET "Jobs" = NULL WHERE "Id" = {0}"""),
        ("children", """UPDATE "elsa_engine_actor" SET "Children" = '[]' WHERE "Id" = {0}""",
            """UPDATE "elsa_engine_actor" SET "Children" = NULL WHERE "Id" = {0}"""),
        ("handles", """UPDATE "elsa_engine_actor" SET "CustomHandles" = '[]' WHERE "Id" = {0}""",
            """UPDATE "elsa_engine_actor" SET "CustomHandles" = NULL WHERE "Id" = {0}"""),
        ("news for its parent", """UPDATE "elsa_engine_actor" SET "Parent" = 'parent', "TerminalRevision" = "TerminalRevision" - 1 WHERE "Id" = {0}""",
            """UPDATE "elsa_engine_actor" SET "Parent" = NULL, "TerminalRevision" = "TerminalRevision" + 1 WHERE "Id" = {0}"""),
        ("a park", """UPDATE "elsa_engine_actor_list" SET "ParkAt" = 1 WHERE "Reference" = (SELECT "Reference" FROM "elsa_engine_actor" WHERE "Id" = {0})""",
            """UPDATE "elsa_engine_actor_list" SET "ParkAt" = NULL WHERE "Reference" = (SELECT "Reference" FROM "elsa_engine_actor" WHERE "Id" = {0})"""),
        ("a status without a window", $$"""
            UPDATE "elsa_engine_actor_list" SET "Status" = {{(int)InstanceStatus.Faulted}}
            WHERE "Reference" = (SELECT "Reference" FROM "elsa_engine_actor" WHERE "Id" = {0})
            """, $$"""
            UPDATE "elsa_engine_actor_list" SET "Status" = {{(int)InstanceStatus.Finished}}
            WHERE "Reference" = (SELECT "Reference" FROM "elsa_engine_actor" WHERE "Id" = {0})
            """),
        ("a subscription", """INSERT INTO "elsa_engine_subscription" ("Key", "Actor", "Wait", "Partition") VALUES ('leftover', {0}, 'wait', 0)""",
            """DELETE FROM "elsa_engine_subscription" WHERE "Actor" = {0}"""),
        ("a message", """
            INSERT INTO "elsa_engine_message" ("Id", "InboxScope", "JobGeneration", "Seq", "Partition", "Target", "Kind", "Due", "Seen",
                "Attempts", "Trial", "Done")
            SELECT 'leftover', 0, 0, max("Seq") + 1, 0, {0}, 'leftover', 0, 0, 0, 0, false FROM "elsa_engine_message"
            """, """DELETE FROM "elsa_engine_message" WHERE "Id" = 'leftover' AND "Target" = {0}""")
    ];

    internal Contract.IActorRetentionPolicies Policies => policies;

    /// <summary>Deletes everything whose window has passed, in pages of <paramref name="limit"/>.</summary>
    internal async Task<(int Deleted, int Unreadable, int Pages)> SweepAsync(int limit = 100)
    {
        var (deleted, unreadable, pages) = (0, 0, 0);
        Contract.ActorRetentionCursor? from = null;
        do
        {
            var page = await policies.DeleteExpiredAsync(scope, actor, limit, from, token);
            (deleted, unreadable, pages, from) = (deleted + page.Deleted, unreadable + page.Unreadable, pages + 1, page.Next);
        } while (from is not null);
        return (deleted, unreadable, pages);
    }

    /// <summary>A run is kept while it still has something to do, and deleted once it has not.</summary>
    internal async Task CheckLeftoversAsync(Contract.ActorRef run)
    {
        await using var db = open();
        var id = await ReadActorAsync(db, run);
        foreach (var (leftover, plant, remove) in Leftovers)
        {
            Require(await db.Database.ExecuteSqlRawAsync(plant, [id], token) == 1, $"the fixture gives the ended run {leftover}");
            Require(await SweepAsync() is { Deleted: 0 } && !await IsRetiredAsync(db, run), $"a sweep keeps an ended run with {leftover}");
            await db.Database.ExecuteSqlRawAsync(remove, [id], token);
        }
        Require(await SweepAsync() is { Deleted: 1 }, "the next sweep deletes the run once nothing is left to do");
        await RequireDeletedAsync(run);
    }

    /// <summary>Two hosts sweep at once. Every run is deleted once.</summary>
    internal async Task CheckTwoHostsAsync(IReadOnlyList<Contract.ActorRef> runs)
    {
        var sweeps = await Task.WhenAll(Task.Run(() => SweepAsync(2), token), Task.Run(() => SweepAsync(2), token));
        var rest = await SweepAsync();
        Require(sweeps.Sum(sweep => sweep.Deleted) + rest.Deleted == runs.Count, "two hosts that sweep at once delete every run once");
        foreach (var run in runs) await RequireDeletedAsync(run);
    }

    internal async Task RequireDeletedAsync(Contract.ActorRef run)
    {
        await using var db = open();
        Require(await IsRetiredAsync(db, run) && await StoredRunData.CountAsync(db, scope.Tenant, run.Id, token) == 0,
            "a deleted run keeps only the row that says so");
    }

    internal async Task<bool> IsRetiredAsync(KernelDb db, Contract.ActorRef run)
    {
        var id = await ReadActorAsync(db, run);
        return await db.Instances.AsNoTracking().Where(row => row.Id == id).Select(row => row.Retired).SingleAsync(token);
    }

    private Task<string> ReadActorAsync(KernelDb db, Contract.ActorRef run) =>
        db.Database.SqlQuery<string>($"""
            SELECT "Actor" AS "Value" FROM "elsa_engine_root" WHERE "Tenant" = {scope.Tenant} AND "Reference" = {run.Id}
            """).SingleAsync(token);

    internal static void Require(bool condition, string witness)
    {
        if (!condition) throw new InvalidOperationException(witness);
        Console.WriteLine("ok " + witness);
    }
}
