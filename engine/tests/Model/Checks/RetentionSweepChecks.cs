using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>The retention sweep of one store: which ended runs a page deletes, and what it leaves behind.</summary>
internal sealed class RetentionSweepChecks(ActorCore.IActorRetentionPolicies policies, ActorCore.IActorType actor, ActorCore.BoundScope scope,
    Func<EngineDb> open, CancellationToken token)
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

    internal ActorCore.IActorRetentionPolicies Policies => policies;

    /// <summary>Deletes everything whose window has passed, in pages of <paramref name="limit"/>.</summary>
    internal async Task<(int Deleted, int Unreadable, int Pages)> SweepAsync(int limit = 100)
    {
        var (deleted, unreadable, pages) = (0, 0, 0);
        ActorCore.ActorRetentionCursor? from = null;
        do
        {
            var page = await policies.DeleteExpiredAsync(scope, actor, limit, from, token);
            (deleted, unreadable, pages, from) = (deleted + page.Deleted, unreadable + page.Unreadable, pages + 1, page.Next);
        } while (from is not null);
        return (deleted, unreadable, pages);
    }

    /// <summary>A run is kept while it still has something to do, and deleted once it has not.</summary>
    internal async Task CheckLeftoversAsync(ActorCore.ActorRef run)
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
    internal async Task CheckTwoHostsAsync(IReadOnlyList<ActorCore.ActorRef> runs)
    {
        var sweeps = await Task.WhenAll(Task.Run(() => SweepAsync(2), token), Task.Run(() => SweepAsync(2), token));
        var rest = await SweepAsync();
        Require(sweeps.Sum(sweep => sweep.Deleted) + rest.Deleted == runs.Count, "two hosts that sweep at once delete every run once");
        foreach (var run in runs) await RequireDeletedAsync(run);
    }

    /// <summary>
    /// The row that says a run is deleted answers late questions about it for a week. Then <paramref name="store"/> removes the
    /// run's last rows, once no child needs them.
    /// </summary>
    internal async Task CheckExpiryAsync(ComposedStore store, ActorCore.ActorRef run)
    {
        await using var db = open();
        var actor = await ReadActorAsync(db, run);
        await store.SweepAsync(token);
        Require(await IsRetiredAsync(db, run), "a run that was just deleted keeps the row that says so");
        await PassAsync(db, actor, TimeSpan.FromDays(7), "week");
        Require(await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "elsa_engine_root_response" ("Reference", "ResponseKey", "CapturedAt", "Present") VALUES ({run.Id}, {new string('a', 64)}, 1, false)
            """, token) == 1, "the fixture gives the deleted run a stored response");
        var child = await db.Instances.AsNoTracking().SingleAsync(row => row.Id == actor, token);
        (child.Id, child.Parent, child.Retired) = ("child", actor, false);
        db.Instances.Add(child);
        await db.SaveChangesAsync(token);
        await store.SweepAsync(token);
        Require(await IsRetiredAsync(db, run), "the last rows of a deleted run stay while a child names it as its parent");
        db.Instances.Remove(child);
        await db.SaveChangesAsync(token);
        await store.SweepAsync(token);
        Require(await IsRetiredAsync(db, run), "a sweep does not look at the same run again on the same day");
        await PassAsync(db, actor, TimeSpan.FromDays(1), "day");
        var children = Json.Write(new[] { new CreationAddress("0/child-a", 1), new CreationAddress("0/child-b", 1) });
        Require(await db.Database.ExecuteSqlRawAsync($$"""
            INSERT INTO "elsa_engine_child_cascade" ("Reference", "Revision", "Cursor", "Children")
            VALUES ({0}, 1, 1, {{(db.Database.IsNpgsql() ? "CAST({1} AS jsonb)" : "{1}")}})
            """, [run.Id, children], token) == 1, "the fixture gives the deleted run children to delete");
        await store.SweepAsync(token);
        Require(await IsRetiredAsync(db, run), "the last rows of a run that still has to delete its children stay");
        await db.Database.ExecuteSqlAsync($"""DELETE FROM "elsa_engine_child_cascade" WHERE "Reference" = {run.Id}""", token);
        await PassAsync(db, actor, TimeSpan.FromDays(1), "day");
        await store.SweepAsync(token);
        Require(await CountLastRowsAsync(db, run, actor) == 0, "a week after its deletion nothing is left of a run");
        Require(await store.Snapshot.IsDeletedAsync(scope.Tenant, run.Id, token),
            "a run without any rows still reads as deleted");
    }

    /// <summary>The last rows of a run that a schedule started go too, once the runs that came from it are deleted.</summary>
    internal async Task CheckScheduledAsync(IWorkerStore store, ActorCore.ActorRef run)
    {
        await using var db = open();
        var actor = await ReadActorAsync(db, run);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "elsa_engine_schedule_lineage" ("Tenant", "Reference", "RootReference", "Retired")
            VALUES ({scope.Tenant}, {run.Id}, {run.Id}, false), ({scope.Tenant}, 'descendant', {run.Id}, false)
            """, token);
        Require(await SweepAsync() is { Deleted: 1 }, "a sweep deletes the data of a scheduled run");
        await PassAsync(db, actor, TimeSpan.FromDays(7), "week");
        await store.SweepAsync(token);
        Require(await IsRetiredAsync(db, run), "the last rows of a scheduled run stay while a run that came from it exists");
        await db.Database.ExecuteSqlAsync($"""UPDATE "elsa_engine_schedule_lineage" SET "Retired" = true WHERE "Reference" = 'descendant'""", token);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "elsa_engine_schedule" ("Tenant", "Key", "Definition", "Reference", "ActorType") VALUES ({scope.Tenant}, 'key', 'definition', {run.Id}, 'type')
            """, token);
        await PassAsync(db, actor, TimeSpan.FromDays(1), "day");
        await store.SweepAsync(token);
        Require(await IsRetiredAsync(db, run), "the last rows of a schedule itself stay");
        await db.Database.ExecuteSqlAsync($"""DELETE FROM "elsa_engine_schedule" WHERE "Reference" = {run.Id}""", token);
        // A live member of another tenant must neither pin this run nor be swept with it.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "elsa_engine_schedule_lineage" ("Tenant", "Reference", "RootReference", "Retired")
            VALUES ('other-tenant', 'other-descendant', {run.Id}, false)
            """, token);
        await PassAsync(db, actor, TimeSpan.FromDays(1), "day");
        await store.SweepAsync(token);
        Require(await CountLastRowsAsync(db, run, actor) == 0, "a week after its deletion nothing is left of a scheduled run");
        Require(await db.Database.ExecuteSqlAsync($"""
            DELETE FROM "elsa_engine_schedule_lineage" WHERE "Tenant" = 'other-tenant' AND "Reference" = 'other-descendant'
                AND "RootReference" = {run.Id} AND "Retired" = false
            """, token) == 1, "an active descendant of another tenant does not keep this run and survives the sweep");
    }

    private async Task PassAsync(EngineDb db, string actor, TimeSpan time, string name) =>
        Require(await db.Database.ExecuteSqlAsync($"""
            UPDATE "elsa_engine_actor" SET "KeepUntil" = "KeepUntil" - {(long)time.TotalMilliseconds + 1}
            WHERE "Id" = {actor} AND "KeepUntil" IS NOT NULL
            """, token) == 1, $"the fixture lets a {name} pass");

    private Task<long> CountLastRowsAsync(EngineDb db, ActorCore.ActorRef run, string actor) =>
        db.Database.SqlQuery<long>($"""
            SELECT (SELECT count(*) FROM "elsa_engine_root" WHERE "Reference" = {run.Id})
                + (SELECT count(*) FROM "elsa_engine_actor" WHERE "Id" = {actor})
                + (SELECT count(*) FROM "elsa_engine_root_response" WHERE "Reference" = {run.Id})
                + (SELECT count(*) FROM "elsa_engine_schedule_lineage" WHERE "Reference" = {run.Id})
                + (SELECT count(*) FROM "elsa_engine_journal" WHERE "Actor" = {actor}) AS "Value"
            """).SingleAsync(token);

    internal async Task RequireDeletedAsync(ActorCore.ActorRef run)
    {
        await using var db = open();
        Require(await IsRetiredAsync(db, run) && await StoredRunData.CountAsync(db, scope.Tenant, run.Id, token) == 0,
            "a deleted run keeps only the row that says so");
    }

    internal async Task<bool> IsRetiredAsync(EngineDb db, ActorCore.ActorRef run)
    {
        var id = await ReadActorAsync(db, run);
        return await db.Instances.AsNoTracking().Where(row => row.Id == id).Select(row => row.Retired).SingleAsync(token);
    }

    private Task<string> ReadActorAsync(EngineDb db, ActorCore.ActorRef run) =>
        db.Database.SqlQuery<string>($"""
            SELECT "Actor" AS "Value" FROM "elsa_engine_root" WHERE "Tenant" = {scope.Tenant} AND "Reference" = {run.Id}
            """).SingleAsync(token);

    internal static void Require(bool condition, string witness)
    {
        if (!condition) throw new InvalidOperationException(witness);
        Console.WriteLine("ok " + witness);
    }
}
