using System.Data.Common;
using System.Diagnostics;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;
using PublicActor = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using static Elsa.Workflows.Engine.Testing.NativeTerminalFixture;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>The retention sweep on a database server: windows, protection, and runs that other connections use at the same time.</summary>
internal static class ServerRootRetentionChecks
{
    private const string Done = "done";
    private const string Wait = "wait";

    internal static async Task<int> RunAsync()
    {
        var connection = ServerDatabase.Connection;
        var beforeLock = new BeforeLock();
        var options = new DbContextOptionsBuilder<EngineDb>().UseServer(connection).AddInterceptors(beforeLock).Options;
        EngineDb Open() => ProductStore.OpenServer(options);
        ComposedStore Store() => new(Open);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var stop = deadline.Token;
        await using (var db = Open())
            Check(await ServerDatabase.IsEmptyAsync(db, stop), "the retention fixture uses an empty store");
        var cold = Store();
        await ProductStore.PrepareAsync(Open, stop);
        var reads = await ProductStore.OpenReadsAsync(cold, Open, stop);
        var blue = ContractScopes.Bind("retention-blue");
        var red = ContractScopes.Bind("retention-red");
        var ingress = ProductStore.OpenIngress(Open, PublicActor.ActorType, (_, _) => true, (_, _) => true);
        var runtime = new WorkflowRuntime(ingress, reads);
        var registry = new WorkflowRegistry()
            .Add(Wf.Workflow(Done, TestWf.Sequence("done")))
            .Add(Wf.Workflow(Wait, TestWf.Node<Gate>("receive")));
        ActorCore.ActorRef? protectedRun = null;
        var actor = new PublicActor([new ReceiptModel(new NativeExecutionModel(registry, new NativeOptions()), run => run.Ref == protectedRun)]);
        var policies = new RootRetention(new DeliveryStore(Open), PublicActor.ActorType);
        var sweeps = new RetentionSweepChecks(policies, actor, blue, Open, stop);

        var host = await HostAsync();
        await host.HeartbeatAsync(Defaults.Lease, stop);
        await using var owner = await host.ActivateAsync(0, stop) ?? throw new InvalidOperationException("The fixture owner could not take its partition.");
        var expired = await EndAsync(blue, "expired");
        var otherTenant = await EndAsync(red, "expired");
        var running = await StartAsync(blue, "running", Wait);
        await DriveAsync(blue, running, InstanceStatus.Running);
        protectedRun = await StartAsync(blue, "protected", Wait);
        await DriveAsync(blue, protectedRun.Value, InstanceStatus.Running);
        Check((await runtime.TerminateAsync(blue, "cancel-protected", (await reads.GetAsync(blue, protectedRun.Value, stop))!, cancellationToken: stop))
            .Outcome == ActorCore.AdmissionOutcome.Accepted, "the run with an unanswered receipt is cancelled");
        await DriveAsync(blue, protectedRun.Value, InstanceStatus.Cancelled);

        Check(await sweeps.SweepAsync() is (0, 0, 1), "a sweep without a policy keeps every run");
        await ApplyAsync(0, new(Finished: TimeSpan.FromHours(1), Cancelled: TimeSpan.Zero));
        Check(await sweeps.SweepAsync() is { Deleted: 0 }, "a sweep keeps a run inside its window and a run that its model protects");
        await ApplyAsync(1, new(Finished: TimeSpan.Zero, Cancelled: TimeSpan.Zero));
        Check(await sweeps.SweepAsync(limit: 1) is { Deleted: 1, Pages: > 1 }, "a sweep deletes the expired run and passes the protected one");
        await sweeps.RequireDeletedAsync(expired);
        Check(await reads.GetAsync(blue, expired, stop) is null && await reads.GetAsync(blue, protectedRun.Value, stop) is not null &&
            await reads.GetAsync(blue, running, stop) is not null && await reads.GetAsync(red, otherTenant, stop) is not null,
            "the protected run, the running run and the other tenant's run stay readable");
        Check((await ingress.SendAsync(blue, new ActorCore.Target.Ref(expired), "late", "signal", cancellationToken: stop)).Outcome ==
            ActorCore.AdmissionOutcome.Refused, "a deleted run accepts no message");
        await sweeps.CheckExpiryAsync(cold, expired);
        // The owner still remembers the run it finished last.
        var remembered = await EndAsync(blue, "remembered");
        Check(await sweeps.SweepAsync() is { Deleted: 1 }, "a sweep deletes the run that the owner finished last");
        await sweeps.CheckExpiryAsync(cold, remembered);
        var scheduled = await EndAsync(blue, "scheduled");
        Check(true, "an owner goes on after the last rows of a run that it remembers are gone");
        await sweeps.CheckScheduledAsync(cold.WorkerStore, scheduled);

        await sweeps.CheckLeftoversAsync(await EndAsync(blue, "leftovers"));
        var many = new List<ActorCore.ActorRef>();
        for (var number = 0; number < 9; number++) many.Add(await EndAsync(blue, $"many-{number}"));
        await sweeps.CheckTwoHostsAsync(many);

        // An admission holds the run's row. The sweep neither waits for it nor deletes the run under it.
        var held = await EndAsync(blue, "held");
        await using (var db = Open())
        {
            await using var admission = await db.Database.BeginTransactionAsync(stop);
            await db.Database.ExecuteSqlAsync($"""SELECT 1 FROM "elsa_engine_actor" WHERE "Reference" = {held.Id} FOR SHARE""", stop);
            var started = Stopwatch.GetTimestamp();
            Check(await sweeps.SweepAsync() is { Deleted: 0 } && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(5),
                "a sweep passes a run that another connection holds");
        }

        // A run that changed after the page was read is judged again by a later sweep.
        beforeLock.Run = () => MoveRevisionAsync(1);
        Check(await sweeps.SweepAsync() is { Deleted: 0 } && beforeLock.Run is null, "a sweep keeps a run that changed after it was judged");
        await MoveRevisionAsync(-1);

        // A command that commits after the page was read and before its rows are locked keeps the run.
        beforeLock.Run = async () =>
        {
            var view = (await reads.GetAsync(blue, held, stop))!;
            var admitted = await ingress.SendAsync(blue, new ActorCore.Target.Ref(held), "delete", ActorCore.Kinds.Delete,
                Elsa.Actors.Durable.Json.Write(new ActorCore.OperatorCommand(view.Selection)), cancellationToken: stop);
            Check(admitted.Outcome == ActorCore.AdmissionOutcome.Accepted, "a command is admitted while the sweep looks at its run");
        };
        Check(await sweeps.SweepAsync() is { Deleted: 0 } && beforeLock.Run is null, "the sweep leaves the run to the command");
        await using (var db = Open())
            while (!await sweeps.IsRetiredAsync(db, held)) await NextAsync();
        await sweeps.RequireDeletedAsync(held);

        // A longer window waits for the page that was read under the shorter one, and holds from then on.
        var last = await EndAsync(blue, "last");
        var extension = Task.CompletedTask;
        beforeLock.Run = async () =>
        {
            extension = ApplyAsync(2, new(Finished: TimeSpan.FromHours(1)));
            Check(await Task.WhenAny(extension, Task.Delay(300, stop)) != extension, "a policy change waits for the page that is being deleted");
        };
        Check(await sweeps.SweepAsync() is { Deleted: 1 }, "the page is deleted under the policy it was read with");
        await extension;
        await sweeps.RequireDeletedAsync(last);
        await EndAsync(blue, "later");
        Check(await sweeps.SweepAsync() is { Deleted: 0 }, "the next sweep follows the longer window");
        await CheckRecordedValuesAsync();
        return 0;

        // Two hosts expire recorded values at the same time.
        async Task CheckRecordedValuesAsync()
        {
            const int count = 500;
            await using var db = Open();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "elsa_engine_recorded_value" ("Tenant", "Reference", "Revision", "Ordinal", "Kind", "Key", "ActivityExecution", "RecordedAt", "Status", "Size", "ExpiresAt", "Payload")
                SELECT {blue.Tenant}, 'values', 1, number, 1, 'key', 'activity', 1, {(int)Contract.ActorRecordedValueStatus.Recorded}, 1, number, {new byte[] { 1 }}
                FROM generate_series(1, {count}) number
                """, stop);
            var expired = await Task.WhenAll(ExpireAllAsync(), ExpireAllAsync());
            Check(expired.Sum() + await ExpireAllAsync() == count, "two hosts that expire recorded values at once expire each of them once");
            Check(await db.Database.SqlQuery<int>($"""
                SELECT count(*)::integer AS "Value" FROM "elsa_engine_recorded_value"
                WHERE "Status" = {(int)Contract.ActorRecordedValueStatus.Expired} AND "Payload" IS NULL AND "ExpiresAt" IS NULL AND "Size" = 1
                """).SingleAsync(stop) == count, "an expired value loses its payload and keeps its record");
        }

        async Task<int> ExpireAllAsync()
        {
            var total = 0;
            while (await reads.ExpireRecordedValuesAsync(blue, stop) is > 0 and var page) total += page;
            return total;
        }

        async Task MoveRevisionAsync(int by)
        {
            await using var db = Open();
            await db.Database.ExecuteSqlAsync($"""
                UPDATE "elsa_engine_actor" SET "Revision" = "Revision" + {by}, "TerminalRevision" = "TerminalRevision" + {by} WHERE "Reference" = {held.Id}
                """, stop);
        }

        async Task ApplyAsync(long revision, ActorCore.ActorRetentionWindows windows) =>
            Check((await policies.TryApplyRetentionPolicyAsync(blue, revision, windows, long.MaxValue, cancellationToken: stop)).Outcome ==
                ActorCore.ActorRetentionPolicyChangeOutcome.Applied, "the store records the tenant's retention policy");

        async Task<ActorCore.ActorRef> StartAsync(ActorCore.BoundScope scope, string id, string definition) =>
            (await runtime.StartAsync(scope, id, NativeExecutionModel.Start(definition), cancellationToken: stop)).Actor!.Value;

        async Task<ActorCore.ActorRef> EndAsync(ActorCore.BoundScope scope, string id)
        {
            var run = await StartAsync(scope, id, Done);
            await DriveAsync(scope, run, InstanceStatus.Finished);
            return run;
        }

        async Task<OwnerHost> HostAsync()
        {
            var store = Store();
            return new([new OwnerDriver("retention-owner", 0, store.WorkerStore, await ProductStore.BindOwnerAsync(store, actor, stop), new DriverOptions { Partitions = 1 })]);
        }

        async Task NextAsync()
        {
            // The whole check can take longer than one lease.
            await host.HeartbeatAsync(Defaults.Lease, stop);
            await owner.WokenAsync(null, stop);
            await owner.RunAsync(stop);
        }

        async Task DriveAsync(ActorCore.BoundScope scope, ActorCore.ActorRef target, InstanceStatus status)
        {
            while (await cold.ReadFirstRootAsync(scope.Tenant, target.Id, stop) is not { } image || image.Status != status) await NextAsync();
        }
    }

    /// <summary>Runs an action once, right before the sweep locks the runs it is about to delete.</summary>
    private sealed class BeforeLock : DbCommandInterceptor
    {
        internal Func<Task>? Run { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Run is { } run && command.SkipsHeld() &&
                command.CommandText.Contains("elsa_engine_actor", StringComparison.Ordinal))
            {
                Run = null;
                await run();
            }
            return result;
        }
    }

    private static void Check(bool pass, string description) => RetentionSweepChecks.Require(pass, description);
}
