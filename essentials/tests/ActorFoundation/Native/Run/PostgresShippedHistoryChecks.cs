using Kernel.Foundation.Hosting;
using System.Text.Json;
using Kernel.EntityFramework;
using Kernel.Native.Preview;
using Kernel.WorkflowActor;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;
using PublicActor = Kernel.WorkflowActor.WorkflowActor;

namespace Kernel.Native.Run;

/// <summary>
/// A run's row in the actor list and in workflow history: both follow its terminal and Park marks, a deletion removes the
/// history row in its own commit, and a read refuses tables that another schema shadows.
/// </summary>
internal static class PostgresShippedHistoryChecks
{
    private const string ShadowSchema = "composed_shadow";
    private const string Model = "composed";
    private const string Definition = "definition-a";

    private sealed record Header(string Model, string Definition, string TypeData, KeyValuePair<string, string>[] Labels, bool EscapedState);

    internal static async Task<int> RunAsync(bool inBatch)
    {
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Use an empty dedicated PostgreSQL database.");
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
        KernelDb OpenFor(DbContextOptions<KernelDb> configured) => ProductStore.OpenPostgres(configured);
        KernelDb Open() => OpenFor(options);
        EfStore Store() => new(Open, postgres: true, fenceInBatch: inBatch) { CommitSql = CommitSql.Owned };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var stop = timeout.Token;
        await using var db = Open();
        Check(await PostgresFixtureDatabase.IsEmptyAsync(db, stop), "the history fixture uses an empty PostgreSQL database");

        var cold = Store();
        var admission = new PostgresRootAdmission(Open, TimeSpan.FromHours(1));
        await ProductStore.PrepareAsync(Open, stop);

        // A root of the real store path: started, finished, then retired by a selected Delete.
        var tenant = EmbeddedTenant.Bind("compose");
        var cursor = await admission.OpenJournalCursorAsync(stop);
        var reads = new RootReads(cold, cursor, 12);
        var ingress = await cold.OpenSelectedRootIngressAsync(PublicActor.ActorType, TimeSpan.FromHours(1),
            (scope, _) => ReferenceEquals(scope, tenant), stop, (scope, _) => ReferenceEquals(scope, tenant));
        var runtime = new WorkflowRuntime(ingress, reads);
        var actorType = new PublicActor([new NativeExecutionModel(new WorkflowRegistry().Add(Wf.Workflow("finish", TestWf.Sequence("instant"))))]);
        var target = (await runtime.StartAsync(tenant, "retired", NativeExecutionModel.Start("finish"), cancellationToken: stop)).Actor!.Value;
        var kept = (await runtime.StartAsync(tenant, "kept", NativeExecutionModel.Start("finish"), cancellationToken: stop)).Actor!.Value;
        EfStore.RootImage finished;
        await using (var owner = await Own("first"))
        {
            finished = await Drive(owner, target);
            await Drive(owner, kept);
        }
        var type = (await cold.ReadRootActorAsync(tenant.Tenant, target.Id, stop))!.Value.Item.Type;
        Check(await HistoryRows(target) == 1 && (await cold.ReadRootWorkflowHistoryAsync(tenant.Tenant, type, null, null, null, null, null, null, 10, stop))
                .Items.Select(item => item.Reference).Order(StringComparer.Ordinal).SequenceEqual(new[] { target.Id, kept.Id }.Order(StringComparer.Ordinal)),
            "both finished roots of the real path are in workflow history");

        var selection = (await reads.GetAsync(tenant, target, stop))!.Selection;
        Check((await ingress.SendAsync(tenant, new Contract.Target.Ref(target), "delete-retired", Contract.Kinds.Delete,
            JsonSerializer.Serialize(new Contract.OperatorCommand(selection)), cancellationToken: stop)).Outcome == Contract.AdmissionOutcome.Accepted,
            "a selected Delete of the finished root is admitted");
        var command = (await admission.ReadDueRootOperatorAsync(tenant.Tenant, target.Id, stop))!;
        await SuppressedHistoryDeleteRollsBack();
        await using (var owner = await Own("second"))
            for (var turn = 0; !(await Inbox(command)).Done; turn++)
            {
                if (turn == 50) throw new InvalidOperationException("The retirement did not land.");
                await owner.WokenAsync(null, stop);
                await owner.RunAsync(stop);
            }
        Check(await HistoryRows(target) == 0 && await HistoryRows(kept) == 1 &&
            (await cold.ReadJournalOfAsync(0, finished.Actor.Id, 0, stop)) is [{ Revision: -1, Entries: """["delete"]""" }],
            "retirement deletes only the retired root's history row, and the residue check admits the deletion marker");
        Check((await cold.ReadRootWorkflowHistoryAsync(tenant.Tenant, type, null, null, null, null, null, null, 10, stop)).Items is [{ Reference: var left }] &&
            left == kept.Id, "workflow history lists the kept root alone");

        // Two seeded runs: one ends and one parks. Their marks show together in the list, in point reads and in history.
        var header = DurableKeyJson.Write(new Header(Model, Definition, "{}", [new("definition", Definition)], false));
        foreach (var name in new[] { "ended", "parked" })
        {
            var (id, reference) = ("0/" + name, "ref-" + name);
            db.Instances.Add(new InstanceEntity { Id = id, Partition = 0, Model = Model, Definition = Definition, Status = InstanceStatus.Running, State = "{}" });
            await db.SaveChangesAsync(stop);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FoundationRootBirths" ("Reference", "Tenant", "Actor", "Partition", "Creation", "Creator", "Fingerprint")
                VALUES ({reference}, {tenant.Tenant}, {id}, 0, 1, {"creator-" + name}, 'seed');
                UPDATE "Instances" SET "FoundationReference" = {reference}, "FoundationTenant" = {tenant.Tenant}, "FoundationHeader" = {header},
                    "Revision" = 1, "FoundationWriteRevision" = 1 WHERE "Id" = {id};
                """, stop);
            await EfStore.WriteRootListAsync(db, id, header, stop);
        }
        Check((await Seeded(null)) is [{ TerminalRevision: null, ParkAt: null, SupportsSelection: true }, { TerminalRevision: null, ParkAt: null }],
            "both seeded runs are listed as running and unmarked");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Instances" SET "Status" = {(int)InstanceStatus.Finished}, "Revision" = 2, "FoundationWriteRevision" = 2,
                "FoundationTerminalRevision" = 2, "FoundationTerminalAt" = floor(extract(epoch from clock_timestamp()) * 1000)::bigint
            WHERE "Id" = '0/ended';
            UPDATE "Instances" SET "Status" = {(int)InstanceStatus.Faulted}, "Fault" = {DurableKeyJson.Write("parked on purpose")},
                "Revision" = 2, "FoundationWriteRevision" = 2, "FoundationParkAt" = floor(extract(epoch from clock_timestamp()) * 1000)::bigint
            WHERE "Id" = '0/parked';
            """, stop);
        await EfStore.WriteRootListAsync(db, "0/ended", null, stop);
        await EfStore.WriteRootListAsync(db, "0/parked", null, stop);
        var marked = await Seeded(null);
        Check(marked is [{ Reference: "ref-ended", Status: InstanceStatus.Finished, TerminalRevision: 2, EndedAt: > 0, ParkAt: null, ParkFault: null },
                { Reference: "ref-parked", Status: InstanceStatus.Faulted, TerminalRevision: null, EndedAt: null, ParkAt: > 0, ParkFault: "parked on purpose" }] &&
            await Seeded(true) is [{ Reference: "ref-parked" }] && await Seeded(false) is [{ Reference: "ref-ended" }],
            "one list read shows the terminal mark and the Park mark, and the parked filter separates them");
        Check(await cold.ReadRootActorAsync(tenant.Tenant, "ref-parked", stop) is ({ ParkAt: > 0, ParkFault: "parked on purpose", TerminalRevision: null }, > 0) &&
            await cold.ReadRootActorAsync(tenant.Tenant, "ref-ended", stop) is ({ TerminalRevision: 2, ParkAt: null }, > 0),
            "point reads carry the same marks");
        var seeded = (await History(cold)).Items;
        Check(seeded.Select(item => item.Reference).Order(StringComparer.Ordinal).SequenceEqual(["ref-ended", "ref-parked"]) &&
            seeded.Single(item => item.Reference == "ref-ended").UpdatedAt == marked[0].EndedAt,
            "workflow history records both seeded runs");

        await ShadowedHistoryRefused();
        return 0;

        async Task<RootListItem[]> Seeded(bool? parked) => [.. (await cold.ReadRootActorListAsync(tenant.Tenant, "", null, null, [], null, parked,
            10, stop)).Items.Where(item => item.Reference.StartsWith("ref-", StringComparison.Ordinal)).OrderBy(item => item.Reference, StringComparer.Ordinal)];

        // A trigger that skips the history delete leaves the row in place, so the residue check refuses the deletion marker
        // and the whole retirement rolls back: the history row leaves only in the retirement's own commit.
        async Task SuppressedHistoryDeleteRollsBack()
        {
            var store = Store();
            _ = await ProductStore.BindOwnerAsync(store, actorType, stop);
            var lease = (await store.TakeAsync(0, "suppressed-history", Defaults.Lease, stop))!;
            var instance = new InstanceRow(finished.Actor.Id, finished.Model, finished.Definition, finished.Status, finished.State!, finished.Revision, null,
                Creation: finished.Actor.Creation);
            var retirement = new TurnCommit(instance.Id, CreationProtocol.Retire(instance), finished.Revision,
                [], [command.InboxKey], [], [], [], """["delete"]""", Unsubscribe: true, Delete: true) { FoundationRootOperator = command };
            try
            {
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE FUNCTION fixture_keep_history() RETURNS trigger LANGUAGE plpgsql AS $fn$ BEGIN RETURN NULL; END $fn$;
                    CREATE TRIGGER fixture_keep_history BEFORE DELETE ON "FoundationWorkflowHistory"
                    FOR EACH ROW EXECUTE FUNCTION fixture_keep_history();
                    """, stop);
                var result = await store.CommitAsync(new(0, lease.Epoch, lease.Position, Defaults.Lease, false, [retirement], [], []), stop);
                Check(!result.Landed && await HistoryRows(target) == 1 && !(await Inbox(command)).Done &&
                    await cold.ReadFirstRootAsync(tenant.Tenant, target.Id, stop) is { Revision: var revision } && revision == finished.Revision,
                    "a retirement whose history delete is suppressed rolls back the checkpoint, inbox and history row");
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync("""
                    DROP TRIGGER IF EXISTS fixture_keep_history ON "FoundationWorkflowHistory";
                    DROP FUNCTION IF EXISTS fixture_keep_history();
                    """, stop);
                await store.ReleaseAsync(0, lease.Epoch, stop);
            }
        }

        // The history reader refuses an actor list, store marker or history table that an earlier schema of the search path shadows.
        async Task ShadowedHistoryRefused()
        {
            var schema = await db.Database.SqlQueryRaw<string>("""SELECT current_schema() AS "Value" """).SingleAsync(stop);
            using var identifiers = new NpgsqlCommandBuilder();
            var shadowed = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(new NpgsqlConnectionStringBuilder(connection)
                { SearchPath = ShadowSchema + "," + identifiers.QuoteIdentifier(schema) }.ConnectionString).Options;
            var shadow = new EfStore(() => OpenFor(shadowed), postgres: true);
            await db.Database.ExecuteSqlRawAsync($"CREATE SCHEMA {ShadowSchema}", stop);
            Check((await History(shadow)).Items.Count == 2, "the history reader reads through an empty earlier schema");
            foreach (var (relation, label) in new[] { ("FoundationActorList", "actor list"), ("KernelStoreVersions", "kernel marker"),
                ("FoundationWorkflowHistory", "history table") })
            {
                await db.Database.ExecuteSqlRawAsync($"""CREATE TABLE {ShadowSchema}."{relation}" AS TABLE "{relation}" """, stop);
                await Refused(() => History(shadow), "the history reader refuses a shadowed " + label);
                await db.Database.ExecuteSqlRawAsync($"""DROP TABLE {ShadowSchema}."{relation}" """, stop);
            }
            await db.Database.ExecuteSqlRawAsync($"""DROP SCHEMA {ShadowSchema} CASCADE""", stop);
            Check((await History(shadow)).Items.Count == 2, "the history reader reads again once nothing shadows its schema");
        }

        Task<EfStore.RootWorkflowHistoryPage> History(EfStore store) =>
            store.ReadRootWorkflowHistoryAsync(tenant.Tenant, Model, Definition, null, null, null, null, null, 10, stop);

        async Task<int> HistoryRows(Contract.ActorRef root) => await db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM "FoundationWorkflowHistory" WHERE "Tenant" = {tenant.Tenant} AND "Reference" = {root.Id}
            """).SingleAsync(stop);

        async Task<IScopeActivation> Own(string node)
        {
            var store = Store();
            var adapter = await ProductStore.BindOwnerAsync(store, actorType, stop);
            var host = new DurableHost([new Worker(node, 0, store, adapter, new WorkerOptions { Partitions = 1 })]);
            await host.HeartbeatAsync(Defaults.Lease, stop);
            return await host.ActivateAsync(0, stop) ?? throw new InvalidOperationException("The fixture owner could not take its partition.");
        }

        async Task<EfStore.RootImage> Drive(IScopeActivation owner, Contract.ActorRef reference)
        {
            for (var turn = 0; turn < 50; turn++)
            {
                await owner.WokenAsync(null, stop);
                await owner.RunAsync(stop);
                if (await cold.ReadFirstRootAsync(tenant.Tenant, reference.Id, stop) is { Status: InstanceStatus.Finished } image)
                    return image;
            }
            throw new InvalidOperationException("The root did not finish.");
        }

        async Task<MessageEntity> Inbox(Message message)
        {
            await using var read = Open();
            return await read.Messages.AsNoTracking().SingleAsync(row => row.InboxScope == message.InboxKey.Scope && row.Id == message.InboxKey.Id, stop);
        }
    }

    private static async Task Refused<T>(Func<Task<T>> read, string label)
    {
        try { await read(); }
        catch (StoreFormatException) { Check(true, label); return; }
        throw new InvalidOperationException("Expected a refusal: " + label);
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
        Console.WriteLine("ok " + label);
    }
}
