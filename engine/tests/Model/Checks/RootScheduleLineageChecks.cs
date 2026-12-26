using Elsa.Workflows.Engine.Actors;
using System.Collections.Concurrent;
using System.Data.Common;
using Elsa.Workflows.Engine.TestSupport;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.PostgreSql;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class RootScheduleLineageChecks
{
    private static readonly string Tenant = ContractScopes.LongestTenant("tenant-a");

    internal static async Task<int> RunAsync(bool postgres, bool fenceInBatch)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;
        var directory = postgres ? null : Directory.CreateTempSubdirectory("root-schedule-lineage-");
        try
        {
            var options = new DbContextOptionsBuilder<KernelDb>();
            var barrier = new PostgresSettlementBarrier();
            if (postgres)
                options.UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
                    ?? throw new InvalidOperationException("Use a dedicated empty PostgreSQL qualification database."))
                    .AddInterceptors(barrier);
            else
                options.UseSqlite(new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(directory!.FullName, "schedules.db"), Pooling = false, DefaultTimeout = 1
                }.ConnectionString);

            const string workflow = "workflow";
            KernelDb Open() => postgres
                ? PostgresPreviewHosting.CreateShippedContext(options.Options, workflow)
                : KernelDb.ForRoots(options.Options, publicEventHost: new(workflow));
            await using var db = Open();
            if (postgres)
                Require(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "the PostgreSQL qualification database is empty");
            await ProductStore.PrepareAsync(db, token, partitions: postgres ? 2 : 1);
            await ProductStore.BindScheduleOwnerAsync(Open, ScheduleActor.ActorType, token);
            var foundation = postgres ? null
                : new SqliteEmbeddedFoundation(db.Database.GetDbConnection().DataSource, "scheduled-occurrence-relay", workflow);
            if (foundation is not null) await foundation.InstallAsync(token);
            var controls = foundation?.BindScheduleControls(ScheduleActor.ActorType)
                ?? PostgresPreviewHosting.BindScheduleControls(Open, ScheduleActor.ActorType);

            const string typeData = """{"Schedule":{"Kind":"interval","Value":"PT1M"},"StartKey":"unused","Revision":1,"Authority":"lineage-proof"}""";
            var timer = new ScheduleRootKey("definition", "timer-a");
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks = Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
            {
                await start.Task;
                return await SetAsync(Tenant, timer);
            }, token)).ToArray();
            start.SetResult();
            var contenders = await Task.WhenAll(tasks);
            var reference = contenders.Single(item => item.Outcome == Contract.ScheduleControlOutcome.Applied).Actor?.Id
                ?? throw new InvalidOperationException("The winning control supplied no actor reference.");
            Require(contenders.Count(item => item.Outcome == Contract.ScheduleControlOutcome.Duplicate && item.Actor?.Id == reference) == 5,
                "six contending controls yield one exact schedule actor");
            Require(!await db.Instances.AnyAsync(token) && await db.Messages.CountAsync(row => row.InboxScope == 0 && !row.Done, token) == 1,
                "the schedule is a queued creator before its first checkpoint");
            var foreign = (await SetAsync("tenant-b", timer)).Actor?.Id;
            Require(foreign is not null && foreign != reference, "another tenant owns its independent schedule");

            await VerifyOccurrencesAsync(db, Open, foundation, fenceInBatch, timer, reference, foreign!, token);
            if (postgres)
                Require(barrier.ConfirmedSettlementOverlap, "two relays contend on the same birth and creation identity");
            return 0;

            Task<Contract.ScheduleControlResult> SetAsync(string tenant, ScheduleRootKey key) => controls.ApplyScheduleControlAsync(
                ContractScopes.Bind(tenant), key.Definition, key.Key, 1, Contract.ScheduleControlKind.Set, typeData, token).AsTask();
        }
        finally
        {
            directory?.Delete(recursive: true);
        }
    }

    // The lineage proof binds the lineage table to the marker's schema. A complete lineage and birth table pair that
    // the search path resolves in another schema is refused, even when its own definitions are shaped correctly.
    private static async Task VerifyOccurrencesAsync(KernelDb db, Func<KernelDb> open, SqliteEmbeddedFoundation? foundation, bool fenceInBatch,
        ScheduleRootKey timer, string reference, string foreignReference, CancellationToken token)
    {
        var occurrence = new RootScheduleOccurrence(timer, reference, 1, "~timer-a", 1000);
        var pinned = new StartSpec("workflow", """{"Workflow":"version-a"}""", Input: "original");
        var postgres = foundation is null;
        var bound = ContractScopes.Bind(Tenant);
        if (postgres)
        {
            var shared = PostgresPreviewHosting.CreateRequests(open, "scheduled-occurrence-relay", pinned.Model);
            await PostgresPreviewHosting.OpenScheduleOccurrencesAsync(open, bound, pinned.Model, ScheduleActor.ActorType, shared, token);
            try
            {
                await PostgresPreviewHosting.OpenScheduleOccurrencesAsync(() => open(), bound, pinned.Model,
                    ScheduleActor.ActorType, shared, token);
                throw new InvalidOperationException("The relay accepted another database factory's held requests.");
            }
            catch (ArgumentException) { Console.WriteLine("ok the PostgreSQL relay enforces the shared request binding"); }

            var pressure = RootAdmissionPressure.CreateDefault().Backlog.HighWater + 1;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "elsa_engine_partition" SET "Backlog" = "Backlog" + {pressure}
                """, token);
            try
            {
                var throttled = await PostgresPreviewHosting.OpenScheduleOccurrencesAsync(open, bound, pinned.Model,
                    ScheduleActor.ActorType, cancellationToken: token);
                var denied = await throttled.AdmitAsync(Wire(occurrence), new(pinned.Model, pinned.Definition, pinned.Input), token);
                Require(denied is { Outcome: Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.InboxFull, RetryAfter: not null },
                    "a PostgreSQL relay without shared requests still honors the persisted partition backlog");
            }
            finally
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "elsa_engine_partition" SET "Backlog" = "Backlog" - {pressure}
                    """, token);
            }
        }
        var relay = postgres
            ? await PostgresPreviewHosting.OpenScheduleOccurrencesAsync(open, bound, pinned.Model, ScheduleActor.ActorType, cancellationToken: token)
            : foundation!.BindScheduleOccurrences(bound, ScheduleActor.ActorType);
        try
        {
            await relay.AdmitAsync(Wire(occurrence), new(ScheduleActor.ActorType, "{}"), token);
            throw new InvalidOperationException("A host occurrence admitted the auxiliary type as its workflow.");
        }
        catch (ArgumentException) { Console.WriteLine("ok the host occurrence relay enforces the configured primary workflow type"); }
        var before = await db.Messages.CountAsync(token);
        var otherTenant = await AdmitAsync(occurrence with { ScheduleReference = foreignReference }, pinned);
        Require(otherTenant is { Outcome: Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.TargetMismatch },
            "an occurrence cannot use a different tenant's schedule binding");
        var contenders = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => AdmitAsync(occurrence, pinned), token)));
        var first = contenders.Single(item => item.Outcome == Contract.AdmissionOutcome.Accepted);
        Require(first.Actor is not null && contenders.Count(item => item.Outcome == Contract.AdmissionOutcome.Duplicate && item.Actor == first.Actor) == 3 &&
            await db.Messages.CountAsync(token) == before + 1, "a repeated relay acceptance writes one workflow birth and queues one creator");
        Require((await AdmitAsync(occurrence, pinned)) is { Outcome: Contract.AdmissionOutcome.Duplicate } replay && replay.Actor == first.Actor &&
            !await db.Database.SqlQueryRaw<bool>("""SELECT EXISTS (SELECT 1 FROM "elsa_engine_start_receipt") AS "Value" """).SingleAsync(token),
            "replay uses the durable birth even with no generic operation receipt");

        await MustRefuseAsync(occurrence, pinned with { Definition = """{"Workflow":"version-b"}""" });
        await MustRefuseAsync(occurrence with { Due = 2000 }, pinned);
        Require(await db.Messages.CountAsync(token) == before + 1, "changed pinned workflow or due time adds no creator to the existing occurrence");
        var next = await AdmitAsync(occurrence with { ArmGeneration = 2 }, pinned);
        Require(next.Outcome == Contract.AdmissionOutcome.Accepted && next.Actor != first.Actor &&
            await db.Messages.CountAsync(token) == before + 2, "the next arm generation has a distinct occurrence even with the same timer identity");
        Require(!await RetiredAsync(occurrence, first.Actor!.Value.Id),
            "a committed birth awaiting its first checkpoint is not retired");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "elsa_engine_message" WHERE "Target" = (SELECT "Actor" FROM "elsa_engine_root" WHERE "Reference" = {first.Actor?.Id})
            """, token);
        Require((await AdmitAsync(occurrence, pinned)).Actor == first.Actor &&
            await db.Messages.CountAsync(token) == before + 1, "replay does not require or recreate the original inbox row");
        Require(!await RetiredAsync(occurrence, first.Actor.Value.Id), "an absent actor body never proves retirement");
        if (postgres)
        {
            var blocked = occurrence with { ArmGeneration = 3 };
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION schedule_reject_creator() RETURNS trigger LANGUAGE plpgsql AS $body$
                BEGIN RETURN NULL; END; $body$;
                CREATE TRIGGER schedule_reject_creator BEFORE INSERT ON "elsa_engine_message"
                FOR EACH ROW EXECUTE FUNCTION schedule_reject_creator();
                """, token);
            try
            {
                await AdmitAsync(blocked, pinned);
                throw new InvalidOperationException("An occurrence whose creator the database dropped was accepted.");
            }
            catch (DbUpdateException) { }
            finally { await db.Database.ExecuteSqlRawAsync("""DROP TRIGGER schedule_reject_creator ON "elsa_engine_message"; DROP FUNCTION schedule_reject_creator();""", token); }
            Require((await AdmitAsync(blocked, pinned)).Outcome == Contract.AdmissionOutcome.Accepted &&
                await db.Messages.CountAsync(token) == before + 2, "a suppressed PostgreSQL creator rolls back its birth and the exact retry can enqueue it");
        }

        // The inventory fixture leaves schedule creators pending. Keep them out of this workflow-only owner's
        // horizon while preserving the genuine schedule births and the occurrence's ordinary workflow creator.
        var deferred = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_message" AS pending SET "Due" = {long.MaxValue - 1}
            WHERE pending."InboxScope" = 0 AND pending."Due" = 0 AND EXISTS (
                SELECT 1 FROM "elsa_engine_schedule" schedule JOIN "elsa_engine_root" birth
                    ON birth."Reference" = schedule."Reference" AND birth."Tenant" = schedule."Tenant"
                WHERE birth."Creator" = pending."Id" AND birth."Actor" = pending."Target"
                    AND birth."Partition" = pending."Partition" AND birth."Creation" = 1)
            """, token);
        Require(deferred > 0, "the workflow-retirement fixture defers only the pending schedule actors");
        var nextOccurrence = occurrence with { ArmGeneration = 2 };
        var nextActor = next.Actor!.Value;
        await RunRetirementAsync(open, db, postgres, fenceInBatch, pinned.Model, nextActor,
            () => RetiredAsync(nextOccurrence, nextActor.Id), token);
        Require(!await RetiredAsync(nextOccurrence, first.Actor.Value.Id),
            "retirement proof is tied to the exact occurrence birth");
        var unbound = nextOccurrence with { Schedule = new(timer.Definition + "-other", timer.Key + "-other") };
        Require(!await RetiredAsync(unbound, nextActor.Id), "the hosted retirement proof requires the exact bound schedule key");
        var messageCount = await db.Messages.CountAsync(token);
        var retiredReplay = await AdmitAsync(nextOccurrence, pinned);
        Require(retiredReplay is { Outcome: Contract.AdmissionOutcome.Duplicate } && retiredReplay.Actor == nextActor &&
            await db.Messages.CountAsync(token) == messageCount, "the retired birth replays without recreating its inbox");
        await db.Database.ExecuteSqlRawAsync("""UPDATE "elsa_engine_actor" SET "KeepUntil" = 1 WHERE "Retired" """, token);
        await new EfStore(open, postgres, fenceInBatch).SweepAsync(token);
        Require(!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM "elsa_engine_root" WHERE "Reference" = {nextActor.Id}) AS "Value"
                """).SingleAsync(token) && await RetiredAsync(nextOccurrence, nextActor.Id),
            "a scheduled run without any rows still reads as deleted");

        if (postgres)
        {
            // The owner would find the creator at its next poll. The hint makes it look now.
            var shared = PostgresPreviewHosting.CreateRequests(open, "scheduled-occurrence-wake", pinned.Model);
            var signal = new InProcessWakeSignal();
            List<int> woken = [];
            signal.Listen(target => woken.Add(target.Partition));
            (shared.Wake ?? throw new InvalidOperationException("The shared requests carry no wake hint.")).Attach(signal);
            var hinted = await PostgresPreviewHosting.OpenScheduleOccurrencesAsync(open, bound, pinned.Model, ScheduleActor.ActorType, shared, token);
            var due = Wire(occurrence with { ArmGeneration = 4 });
            var workflow = new Contract.StartSpec(pinned.Model, pinned.Definition, pinned.Input);
            var accepted = await hinted.AdmitAsync(due, workflow, token);
            var partition = await db.Database.SqlQuery<int>($"""
                SELECT "Partition" AS "Value" FROM "elsa_engine_root" WHERE "Reference" = {accepted.Actor!.Value.Id}
                """).SingleAsync(token);
            Require(accepted.Outcome == Contract.AdmissionOutcome.Accepted && woken.SequenceEqual([partition]),
                "an accepted occurrence tells its partition's owner once");
            Require((await hinted.AdmitAsync(due, workflow, token)).Outcome == Contract.AdmissionOutcome.Duplicate && woken.Count == 1,
                "a repeated occurrence wakes no owner");
        }

        Task<Contract.Admission> AdmitAsync(RootScheduleOccurrence item, StartSpec spec) =>
            relay.AdmitAsync(Wire(item),
                new(spec.Model, spec.Definition, spec.Input, spec.Ephemeral, (Contract.History)spec.History), token).AsTask();

        static Contract.AcceptedScheduleOccurrence Wire(RootScheduleOccurrence item) =>
            new(item.Schedule.Definition, item.Schedule.Key, new(item.ScheduleReference), item.ArmGeneration, item.TimerDelivery, item.Due);

        Task<bool> RetiredAsync(RootScheduleOccurrence item, string actorReference) =>
            relay.ConfirmRetiredAsync(Wire(item), new(pinned.Model, pinned.Definition, pinned.Input), new(actorReference), token).AsTask();

        async Task MustRefuseAsync(RootScheduleOccurrence item, StartSpec spec)
        {
            try
            {
                await AdmitAsync(item, spec);
                throw new InvalidOperationException("A changed immutable occurrence was accepted.");
            }
            catch (StoreFormatException) { }
        }
    }

    private static async Task RunRetirementAsync(Func<KernelDb> open, KernelDb db, bool postgres, bool fenceInBatch, string type,
        Contract.ActorRef reference, Func<Task<bool>> isRetired, CancellationToken token)
    {
        const string node = "schedule-retirement";
        var actor = new LifecycleActor(type, reference);
        var store = new EfStore(open, postgres, fenceInBatch) { CommitSql = CommitSql.Owned };
        await store.PrepareOwnerAsync(token);
        var roots = postgres ? store.BindWorkerNode(actor.Withholds) : store.BindSqliteWorkerNode(actor.Withholds);
        var adapter = new ActorAdapter(store.WorkerHeaders(roots), actor, store.RootSelfIssuer,
            rootJobHandle: store.RootJobHandle, rootTimedJobClock: store.ReadRootTimedJobPublicationTimeAsync, rootHeldReplies: true);
        Contract.IIngress ingress;
        Contract.IActorReads reads;
        if (postgres)
        {
            var foundation = await PostgresPreviewHosting.OpenFoundationWithOperatorsAsync(open, type, Authorize, cancellationToken: token);
            ingress = foundation;
            reads = foundation;
        }
        else
        {
            var path = db.Database.GetDbConnection().DataSource;
            var requests = SqliteEmbeddedHosting.CreateRequests(path, node, type);
            ingress = await SqliteEmbeddedHosting.OpenFoundationWithOperatorsAsync(path, type, Authorize, requests, token);
            reads = SqliteEmbeddedHosting.CreateFoundationReads(path);
        }

        var partitions = await db.Partitions.CountAsync(token);
        await using var worker = new Worker(node, Enumerable.Range(0, partitions).ToArray(), store, adapter,
            new WorkerOptions { Partitions = partitions, PassTurnBudget = 1 });
        var host = new DurableHost([worker]);
        await host.HeartbeatAsync(Defaults.Lease, token);
        Require(await host.ActivateAsync(0, token) == worker && worker.Fences.Count == partitions,
            $"the fixture holds its partition fences ({(fenceInBatch ? "in-batch" : "checked")})");
        var scope = ContractScopes.Bind(Tenant);
        var completed = await WaitForAsync(reference, Contract.ActorStatus.Finished);
        Require(!await isRetired(), "a finished scheduled workflow still owns its executable pin");

        var child = actor.Descendants[reference];
        // Hold back just this exact creator to distinguish a queued child from a persisted child checkpoint.
        Require(await ChangeChildDueAsync(child, long.MaxValue - 1) == 1 &&
            await reads.GetAsync(scope, child, token) is null && await IsActiveMemberAsync(child),
            "a committed detached creator belongs to the cohort before it has a checkpoint");
        await RetireAsync(reference, completed);
        Require(!await isRetired() && await IsActiveMemberAsync(child),
            "root retirement leaves a queued detached child holding the occurrence");
        Require(await ChangeChildDueAsync(child, 0) == 1, "the exact queued child is released to its owner");
        await WaitForAsync(child, Contract.ActorStatus.Running);
        if (postgres)
            await db.Database.ExecuteSqlRawAsync("""
                ALTER TABLE "elsa_engine_schedule_lineage" ALTER COLUMN "Retired" SET DEFAULT true
                """, token);
        Require((await ingress.SendAsync(scope, new Contract.Target.Ref(child), "dispatch-nested", LifecycleActor.DispatchNested,
            cancellationToken: token)).Outcome == Contract.AdmissionOutcome.Accepted, "a detached child accepts a new turn after root retirement");
        var completedChild = await WaitForAsync(child, Contract.ActorStatus.Finished);
        var grandchild = actor.Descendants[child];
        Require(await IsActiveMemberAsync(grandchild), "a nested detached child inherits the original retired root's cohort");
        if (postgres)
            await db.Database.ExecuteSqlRawAsync("""
                ALTER TABLE "elsa_engine_schedule_lineage" ALTER COLUMN "Retired" DROP DEFAULT
                """, token);
        await RetireAsync(child, completedChild);
        Require(!await isRetired() && await IsActiveMemberAsync(grandchild),
            "retiring the detached child leaves its nested descendant holding the occurrence");
        await WaitForAsync(grandchild, Contract.ActorStatus.Running);
        Require((await ingress.SendAsync(scope, new Contract.Target.Ref(grandchild), "complete-nested", LifecycleActor.Complete,
            cancellationToken: token)).Outcome == Contract.AdmissionOutcome.Accepted, "the nested descendant accepts completion");
        var completedGrandchild = await WaitForAsync(grandchild, Contract.ActorStatus.Finished);
        Require(!await isRetired(), "a finished descendant still belongs to the active cohort before its tombstone");
        await RetireAsync(grandchild, completedGrandchild);
        Require(await isRetired(), "retiring the last exact descendant releases the occurrence while unrelated cohorts remain");

        async Task<Contract.ActorView> WaitForAsync(Contract.ActorRef target, Contract.ActorStatus status)
        {
            while (true)
            {
                await DriveAsync();
                if (await reads.GetAsync(scope, target, token) is { } view && view.Header.Status == status) return view;
            }
        }

        async Task RetireAsync(Contract.ActorRef target, Contract.ActorView view)
        {
            var command = Json.Write(new Contract.OperatorCommand(view.Selection!, ExpectedTarget: target));
            var retired = await ingress.SendAsync(scope, new Contract.Target.Ref(target), "retire-occurrence/" + target.Id,
                Contract.Kinds.Delete, command, cancellationToken: token);
            Require(retired.Outcome == Contract.AdmissionOutcome.Accepted, $"the owner admits selected scheduled workflow retirement ({retired.Outcome})");
            do { await DriveAsync(); } while (await reads.GetAsync(scope, target, token) is not null);
        }

        Task<int> ChangeChildDueAsync(Contract.ActorRef target, long due) => db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_message" AS pending SET "Due" = {due}
            WHERE pending."InboxScope" = 0 AND EXISTS (
                SELECT 1 FROM "elsa_engine_root" birth
                WHERE birth."Reference" = {target.Id} AND birth."Tenant" = {Tenant}
                    AND birth."Creator" = pending."Id" AND birth."Actor" = pending."Target" AND birth."Partition" = pending."Partition")
            """, token);

        Task<bool> IsActiveMemberAsync(Contract.ActorRef target) => db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "elsa_engine_schedule_lineage" WHERE "Tenant" = {Tenant}
                AND "Reference" = {target.Id} AND "RootReference" = {reference.Id} AND NOT "Retired") AS "Value"
            """).SingleAsync(token);

        async Task DriveAsync()
        {
            await worker.WokenAsync(null, token);
            await worker.RunAsync(token);
            if (!worker.Owns) throw new InvalidOperationException("The scheduled retirement fixture lost its owner.");
            await Task.Delay(15, token);
        }

        bool Authorize(Contract.BoundScope bound, Contract.ActorRef target, string kind) =>
            bound.Tenant == Tenant && (target == reference || actor.Descendants.Values.Contains(target)) && kind == Contract.Kinds.Delete;
    }

    private sealed class LifecycleActor(string type, Contract.ActorRef lineageRoot) : Contract.IActorType
    {
        private const string Child = "detached child";
        private const string Grandchild = "detached grandchild";
        internal const string DispatchNested = "fixture.dispatch-nested";
        internal const string Complete = "fixture.complete";
        internal ConcurrentDictionary<Contract.ActorRef, Contract.ActorRef> Descendants { get; } = new();
        public string Type => type;
        public bool Withholds(Contract.ActorHeader header) => false;
        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken cancellationToken)
        {
            var kind = turn.Inbox[0].Kind;
            turn.State = "{}";
            if (turn.Header.Ref == lineageRoot)
                Descendants[turn.Header.Ref] = turn.Start(new(type, Child), detached: true);
            else if (turn.Header.TypeData == Child)
            {
                if (kind != DispatchNested) return ValueTask.CompletedTask;
                Descendants[turn.Header.Ref] = turn.Start(new(type, Grandchild), detached: true);
            }
            else if (turn.Header.TypeData == Grandchild && kind != Complete)
                return ValueTask.CompletedTask;
            turn.End(Contract.ActorStatus.Finished);
            return ValueTask.CompletedTask;
        }
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }

    private sealed class PostgresSettlementBarrier : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _settlers = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _settled;
        internal bool ConfirmedSettlementOverlap => Volatile.Read(ref _settled) >= 2;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO elsa_engine_schedule_lineage", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref _settled) >= 2) _settlers.TrySetResult();
                await _settlers.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }
}
