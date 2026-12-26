using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.TestSupport;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.PostgreSql;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class RootAdmissionPressureChecks
{
    internal static async Task<int> RunAsync(bool postgres, bool inBatch)
    {
        CheckRollbackDuringRefill(TimeSpan.FromSeconds(2), refresh: true);
        CheckRollbackDuringRefill(TimeSpan.FromMilliseconds(500), refresh: false);
        await CheckStartBrakeAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var directory = Directory.CreateTempSubdirectory("root-admission-pressure-");
        var path = Path.Combine(directory.FullName, "pressure.db");
        try
        {
            var options = new DbContextOptionsBuilder<EngineDb>();
            if (postgres)
                options.UseServer(Environment.GetEnvironmentVariable("ENGINE_PREVIEW_POSTGRES")
                    ?? throw new InvalidOperationException("Use an empty dedicated PostgreSQL database."));
            else
                options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());

            var actor = new PressureActor();
            var eventHost = new RootPublicEventHost(actor.Type);
            EngineDb Open() => postgres ? EngineDb.ForRoots(options.Options, eventHost)
                : EngineDb.ForRoots(options.Options, publicEventHost: eventHost);
            var store = new EfStore(Open, postgres);
            await using var db = Open();
            if (postgres)
            {
                Check(await ServerDatabase.IsEmptyAsync(db, token), "the PostgreSQL fixture is empty");
                await ProductStore.PrepareAsync(Open, token);
            }
            else
                await ProductStore.PrepareAsync(db, token);

            const string node = "pressure-node";
            var scope = ContractScopes.Bind("pressure-probe");
            var other = ContractScopes.Bind("separate-tenant");
            var rateClock = new RateClock();
            var pressure = new RootAdmissionPressure(
                new(2, 1, TimeSpan.FromMilliseconds(75), TimeSpan.FromMilliseconds(100)),
                ordinaryCapacity: 1, operatorCapacity: 1, ordinaryRate: new(1, 3), operatorRate: new(1, 2), rateClock);
            var loops = new LoopOptions
            {
                BalanceEvery = TimeSpan.FromMilliseconds(150), HeartbeatEvery = TimeSpan.FromMilliseconds(150),
                PollInterval = TimeSpan.FromMilliseconds(30)
            };
            void Fatal(string cause) => throw new InvalidOperationException(cause);
            bool Authorize(Contract.BoundScope caller, Contract.ActorRef _, string kind) =>
                ReferenceEquals(caller, scope) && kind == Contract.Kinds.Terminate;

            Contract.IIngress ingress;
            Contract.IActorReads reads;
            RuntimeNode owner;
            if (postgres)
            {
                var requests = PostgresPreviewHosting.CreateRequests(Open, node, actor.Type, deduplicationWindow: null, pressure);
                var foundation = await PostgresPreviewHosting.OpenFoundationWithOperatorsAsync(Open, actor.Type, Authorize, requests,
                    cancellationToken: token);
                ingress = foundation;
                reads = foundation;
                owner = await PostgresPreviewHosting.StartAsync(Open, node, actor, Fatal, loops, token, null, requests, fenceInBatch: inBatch);
            }
            else
            {
                var requests = SqliteEmbeddedHosting.CreateRequests(path, node, actor.Type, pressure: pressure);
                ingress = await SqliteEmbeddedHosting.OpenFoundationWithOperatorsAsync(path, actor.Type, Authorize, requests, token);
                reads = new RootReads(store, FoundationReadCursor.For(await StoreIssuer.ReadAsync(db, token)), 8);
                owner = await SqliteEmbeddedHosting.StartFoundationAsync(path, node, actor, Fatal, loops, inBatch, token, requests: requests);
            }

            await using var owned = owner;
            var blocker = await StartAsync(scope, "withhold", "hold");
            var live = await StartAsync(scope, "live", "serve");
            var blocked = new Contract.Target.Ref(blocker);
            var target = new Contract.Target.Ref(live);
            await UntilAsync(async () => (await reads.GetAsync(scope, blocker, token))?.Selection is not null &&
                (await reads.GetAsync(scope, live, token))?.Selection is not null);
            for (var i = 0; i < 3; i++)
                Check(await ingress.SendAsync(scope, blocked, "held-" + i, "work", cancellationToken: token) is
                    { Outcome: Contract.AdmissionOutcome.Accepted }, "withheld ingress enters the due backlog");

            await UntilAsync(() => Task.FromResult(IsFull()));
            Check(await ingress.SendAsync(scope, blocked, "held-0", "work", cancellationToken: token) is
                    { Outcome: Contract.AdmissionOutcome.Duplicate } &&
                await ingress.SendAsync(scope, Start("hold"), "withhold", Contract.Kinds.Start, cancellationToken: token) is
                    { Outcome: Contract.AdmissionOutcome.Duplicate, Actor: { } replay } && replay == blocker,
                "live receipts win while the partition is full");
            Check(await ingress.SendAsync(scope, target, "retry-direct", "work", cancellationToken: token) is
                { Reason: Contract.RefusalReason.InboxFull, RetryAfter: not null }, "a new exact send receives InboxFull");
            Check(await ingress.SendAsync(other, target, "other-tenant", "work", cancellationToken: token) is
                { Reason: Contract.RefusalReason.TargetMismatch }, "pressure does not expose another tenant's exact reference");

            var deadline = DateTimeOffset.UtcNow.AddSeconds(10).ToUnixTimeMilliseconds();
            Check(await ingress.RequestAsync(scope, Start("serve"), "retry-start", Contract.Kinds.Start, null, null,
                new(null, deadline), token) is { RefusalReason: Contract.RefusalReason.InboxFull, RetryAfter: not null, Actor: null },
                "held starts preserve the structured pressure refusal");
            if (postgres)
            {
                await using var blockedDb = Open();
                await using var blockerWrite = await blockedDb.Database.BeginTransactionAsync(token);
                await blockedDb.Database.ExecuteSqlInterpolatedAsync($"""
                    SELECT 1 FROM "elsa_engine_actor" WHERE "Reference" = {live.Id} FOR UPDATE
                    """, token);
                var first = CallAsync(target, "stalled-send", "work");
                await CheckConcurrentBusyAsync(target, "busy-held-send", "work", first);
                await blockerWrite.RollbackAsync(token);
                Check(await first is { RefusalReason: Contract.RefusalReason.InboxFull }, "the first PostgreSQL caller observes pressure after its checkpoint is free");
            }
            else
            {
                await using var writer = new SqliteConnection(new SqliteConnectionStringBuilder
                    { DataSource = path, Pooling = false }.ToString());
                await writer.OpenAsync(token);
                await using var blockerWrite = writer.BeginTransaction(deferred: false);
                var first = CallAsync(Start("serve"), "stalled-start", Contract.Kinds.Start);
                await CheckConcurrentBusyAsync(Start("serve"), "busy-held-start", Contract.Kinds.Start, first);
                var duplicate = await Task.Run(async () => await ingress.SendAsync(scope, Start("hold"), "withhold", Contract.Kinds.Start,
                    cancellationToken: token), token).WaitAsync(TimeSpan.FromSeconds(2), token);
                Check(duplicate is { Outcome: Contract.AdmissionOutcome.Duplicate, Actor: { } existing } && existing == blocker,
                    "an established start replays while the first SQLite held admission still waits for the writer");
                await blockerWrite.RollbackAsync(token);
                Check(await first is { RefusalReason: Contract.RefusalReason.InboxFull }, "the first SQLite caller observes pressure after the writer is free");
            }

            using (pressure.Begin(scope.Tenant, RootAdmissionKind.Input))
            {
                Check(await ingress.SendAsync(scope, target, "busy", "work", cancellationToken: token) is
                    { Reason: Contract.RefusalReason.NodeBusy, RetryAfter: not null }, "ordinary in-flight saturation returns NodeBusy");
                var view = (await reads.GetAsync(scope, blocker, token))!;
                var command = new Contract.OperatorCommand(view.Selection, ExpectedTarget: blocker);
                Check(await ingress.SendAsync(scope, blocked, "relieve", Contract.Kinds.Terminate, Json.Write(command), cancellationToken: token) is
                    { Outcome: Contract.AdmissionOutcome.Accepted }, "selected Terminate uses reserved capacity to shed work");
            }

            await UntilAsync(async () => (await reads.GetAsync(scope, blocker, token))?.Header.Status == Contract.ActorStatus.Cancelled &&
                !IsFull());
            Check(await ingress.SendAsync(scope, target, "retry-direct", "work", cancellationToken: token) is
                { Reason: Contract.RefusalReason.RateLimited }, "the independent tenant Input bucket still applies after relief");
            var retried = await StartAsync(scope, "retry-start", "serve");
            Check(retried != blocker && retried != live, "the refused held start left its operation ID reusable");
            Check(await ingress.SendAsync(scope, Start("serve"), "rate-limit", Contract.Kinds.Start, cancellationToken: token) is
                { Reason: Contract.RefusalReason.RateLimited, RetryAfter: { } retry } && retry > TimeSpan.Zero,
                "exhausting the start bucket returns RateLimited and RetryAfter");
            Check(await StartAsync(other, "other-tenant-start", "serve") != retried, "another tenant has a separate bucket");
            rateClock.Advance(TimeSpan.FromSeconds(2));
            Check(await ingress.SendAsync(scope, target, "retry-direct", "work", cancellationToken: token) is
                { Outcome: Contract.AdmissionOutcome.Accepted }, "the refused exact send left its operation ID reusable after relief");
            await owner.StopAsync(token);
            await db.Partitions.Where(partition => partition.Id == 0)
                .ExecuteUpdateAsync(update => update.SetProperty(partition => partition.Backlog, 10_001), token);
            Contract.IIngress standalone = postgres
                ? await PostgresPreviewHosting.OpenFoundationAsync(Open, actor.Type, cancellationToken: token)
                : await SqliteEmbeddedHosting.OpenFoundationAsync(path, actor.Type, cancellationToken: token);
            Check(await standalone.SendAsync(scope, Start("serve"), "cold-edge-start", Contract.Kinds.Start, cancellationToken: token) is
                    { Reason: Contract.RefusalReason.InboxFull, RetryAfter: not null } &&
                await standalone.SendAsync(scope, Start("serve"), "live", Contract.Kinds.Start, cancellationToken: token) is
                    { Outcome: Contract.AdmissionOutcome.Duplicate, Actor: { } old } && old == live,
                "one-way ingress primes the published pressure list and still replays existing starts");
            if (postgres)
            {
                var singleOptions = new DbContextOptionsBuilder<EngineDb>().UseServer(ServerDatabase.WithOneConnection(db.Database.GetConnectionString()!)).Options;
                var standalonePostgres = await PostgresPreviewHosting.OpenFoundationAsync(OpenWithOwnedConnection, actor.Type, cancellationToken: token);
                Check(await standalonePostgres.SendAsync(scope, Start("serve"), "cold-single-connection-start", Contract.Kinds.Start, cancellationToken: token) is
                        { Reason: Contract.RefusalReason.InboxFull, RetryAfter: not null },
                    "PostgreSQL ingress applies shared pressure using one pooled connection");

                EngineDb OpenWithOwnedConnection()
                {
                    var context = EngineDb.ForRoots(singleOptions);
                    try
                    {
                        context.Database.OpenConnection();
                        return context;
                    }
                    catch
                    {
                        context.Dispose();
                        throw;
                    }
                }
            }
            return 0;

            Contract.Target.Start Start(string typeData) => new(new(actor.Type, TypeData: typeData));

            async Task<Contract.ActorRef> StartAsync(Contract.BoundScope tenant, string id, string typeData)
            {
                var accepted = await ingress.SendAsync(tenant, Start(typeData), id, Contract.Kinds.Start, cancellationToken: token);
                if (accepted is not { Outcome: Contract.AdmissionOutcome.Accepted, Actor: { } reference })
                    throw new InvalidOperationException($"Expected an accepted start, got {accepted}.");
                return reference;
            }

            bool IsFull()
            {
                using var observation = pressure.Begin(scope.Tenant, RootAdmissionKind.Input);
                try { observation.Require(0); }
                catch (RootAdmissionRefused refusal)
                {
                    return refusal.Admission.Reason == Contract.RefusalReason.InboxFull;
                }
                return false;
            }

            Task<Contract.Reply> CallAsync(Contract.Target destination, string id, string kind) =>
                ingress.RequestAsync(scope, destination, id, kind, null, null,
                    new(null, DateTimeOffset.UtcNow.AddSeconds(10).ToUnixTimeMilliseconds()), token).AsTask();

            async Task CheckConcurrentBusyAsync(Contract.Target destination, string id, string kind, Task<Contract.Reply> first)
            {
                await UntilAsync(() =>
                {
                    if (first.IsCompleted) throw new InvalidOperationException("The first held admission must still be waiting.");
                    using var observe = pressure.Begin(scope.Tenant, RootAdmissionKind.Input);
                    return Task.FromResult(observe.IsBusy);
                });
                var refusal = await CallAsync(destination, id, kind).WaitAsync(TimeSpan.FromSeconds(2), token);
                Check(refusal is { RefusalReason: Contract.RefusalReason.NodeBusy, RetryAfter: not null } && !first.IsCompleted,
                    "a second held caller returns NodeBusy while the first admission waits on a physical database lock");
            }

            async Task UntilAsync(Func<Task<bool>> condition)
            {
                while (!await condition()) await Task.Delay(25, token);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void Check(bool pass, string description)
    {
        if (!pass) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }

    private static async Task CheckStartBrakeAsync()
    {
        const string node = "brake-node";
        var own = new HashSet<int> { 0, 1 };
        var clock = new RateClock();
        RootAdmissionPressure Pressure(int burst)
        {
            var pressure = new RootAdmissionPressure(new(2, 1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)),
                ordinaryCapacity: 2, operatorCapacity: 1, ordinaryRate: new(1, burst), operatorRate: new(1, 1), clock);
            // The host has four partitions in its store, holds two of them, and begins 100 starts a second.
            pressure.Brake.Elsewhere(new HashSet<int>(), 4);
            pressure.Brake.Counted(node, own, 100);
            pressure.Brake.Worked(node, TimeSpan.FromSeconds(1), 100);
            return pressure;
        }
        static void Admit(RootAdmissionPressure pressure, RootAdmissionKind kind, int partition, string tenant = "tenant")
        {
            using var attempt = kind == RootAdmissionKind.Start ? pressure.BeginStart(tenant) : pressure.Begin(tenant, kind);
            attempt.Require(partition);
            attempt.Committed();
        }
        static Contract.Admission? Refusal(Action admit)
        {
            try { admit(); return null; }
            catch (RootAdmissionRefused refused) { return refused.Admission; }
        }
        static bool Braked(Contract.Admission? refusal) =>
            refusal is { Reason: Contract.RefusalReason.NodeBusy, RetryAfter: var retry } && retry == TimeSpan.FromSeconds(1);

        var pressure = Pressure(1_000);
        var brake = pressure.Brake;
        for (var start = 0; start < 499; start++) Admit(pressure, RootAdmissionKind.Start, start % 2);
        for (var start = 0; start < 100; start++) Admit(pressure, RootAdmissionKind.Start, 2);
        using (var replayed = pressure.BeginStart("tenant"))
        {
            replayed.Require(0);
            replayed.RolledBack();
        }
        Check(!brake.IsBehind, "starts for another host's owner and a start that was not stored do not make this host behind");
        Admit(pressure, RootAdmissionKind.Start, 0);
        Check(brake.IsBehind, "the starts that a host stored for its own owners make it behind once the last would wait 5 seconds");
        Check(Braked(Refusal(() => Admit(pressure, RootAdmissionKind.Start, 1))), "a start for an owner on a host that is behind is refused as NodeBusy");
        Check(Refusal(() => Admit(pressure, RootAdmissionKind.Start, 2)) is null, "a start for an owner on a host that keeps up is taken");
        Check(Braked(Refusal(() => { using var inline = pressure.BeginInlineStart("tenant"); inline.RequireInlineStart(); })),
            "a start that would run in memory on a host that is behind is refused");
        Check(Refusal(() => Admit(pressure, RootAdmissionKind.TriggeredStart, 0)) is null && brake.ToPublish(node) == 5_010,
            "a start that a timer, a schedule or an event is due for is taken, and waits with the others");
        Check(Refusal(() => Admit(pressure, RootAdmissionKind.Input, 0)) is null && brake.ToPublish(node) == 5_010,
            "a message for a running workflow is taken, and does not wait as a start");

        brake.Elsewhere(new HashSet<int> { 2, 3 }, 4);
        Check(Braked(Refusal(() => pressure.BeginStart("tenant").Dispose())), "a start is refused on arrival once every owner is on a host that is behind");
        Check(Refusal(() => Admit(pressure, RootAdmissionKind.TriggeredStart, 2)) is null, "a triggered start is taken even then");
        brake.Counted(node, own, 0);
        Check(Refusal(() => Admit(pressure, RootAdmissionKind.Start, 0)) is null && Braked(Refusal(() => Admit(pressure, RootAdmissionKind.Start, 2))),
            "a host that has caught up takes starts again, except those for the host that is still behind");

        var limited = Pressure(2);
        limited.Brake.Counted(node, own, 500);
        var braked = Enumerable.Range(0, 5).Count(_ => Braked(Refusal(() => Admit(limited, RootAdmissionKind.Start, 0))));
        limited.Brake.Counted(node, own, 0);
        Admit(limited, RootAdmissionKind.TriggeredStart, 0);
        Check(braked == 5 && Refusal(() => Admit(limited, RootAdmissionKind.Start, 0)) is null, "a start that the brake refuses uses none of its tenant's rate");
        Check(Refusal(() => limited.BeginStart("tenant").Dispose()) is { Reason: Contract.RefusalReason.RateLimited },
            "a tenant's starts share one rate, whatever asks for them, and a start over it is refused on arrival");
        Check(Refusal(() => Admit(limited, RootAdmissionKind.Start, 0, "other")) is null, "another tenant's start is taken");

        // A host that only receives requests has no heartbeat. It reads the store when a request arrives, once in a while.
        var edge = new RootAdmissionPressure(new(2, 1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)),
            ordinaryCapacity: 2, operatorCapacity: 1, ordinaryRate: new(1, 1_000), operatorRate: new(1, 1), clock);
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        edge.Brake.Elsewhere(new HashSet<int> { 0, 1, 2, 3 }, 4);   // what it read last: every owner is on a host that is behind
        edge.RefreshOnDemand(async _ =>
        {
            await refused.Task;                                     // the read runs on another thread and must not answer before the refusal
            edge.Brake.Elsewhere(new HashSet<int>(), 4);            // the owners have caught up since
            read.TrySetResult();
        });
        clock.Advance(edge.Backlog.SampleInterval);
        Check(Braked(Refusal(() => edge.BeginStart("tenant").Dispose())), "a host that only receives requests refuses a start while every owner that it read of is behind");
        refused.TrySetResult();
        await read.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Check(Refusal(() => edge.BeginStart("tenant").Dispose()) is null, "the start that it refused made it read the store again, so it opens once the owners have caught up");
    }

    private static void CheckRollbackDuringRefill(TimeSpan elapsed, bool refresh)
    {
        var clock = new RateClock();
        var pressure = new RootAdmissionPressure(new(2, 1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)),
            ordinaryCapacity: 2, operatorCapacity: 1, ordinaryRate: new(1, 2), operatorRate: new(1, 1), clock);
        using var stalled = pressure.Begin("one", RootAdmissionKind.Input);
        stalled.Require(0);
        clock.Advance(elapsed);
        if (refresh) pressure.Refresh(new Dictionary<int, int>());
        using (var admitted = pressure.Begin("one", RootAdmissionKind.Input))
        {
            admitted.Require(0);
            admitted.Committed();
        }
        stalled.Dispose();
        using (var third = pressure.Begin("one", RootAdmissionKind.Input))
        {
            third.Require(0);
            third.Committed();
        }
        clock.Advance(TimeSpan.FromMilliseconds(500));
        using var next = pressure.Begin("one", RootAdmissionKind.Input);
        try { next.Require(0); }
        catch (RootAdmissionRefused refusal) when (refusal.Admission.Reason == Contract.RefusalReason.RateLimited)
        {
            Console.WriteLine("ok a rollback does not mint a token after " + (refresh ? "full" : "partial") + " refill");
            return;
        }
        throw new InvalidOperationException("A rolled-back reservation incorrectly credited the bucket.");
    }

    internal sealed class RateClock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        internal void Advance(TimeSpan time) => Interlocked.Add(ref ticks, time.Ticks);
    }

    internal sealed class PressureActor : Contract.IActorType
    {
        public string Type => "admission-pressure-probe";
        public bool Withholds(Contract.ActorHeader header) => header.TypeData == "hold";
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token) => throw new NotSupportedException();

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            if (turn.Inbox is [{ Kind: Contract.Kinds.Terminate }]) turn.End(Contract.ActorStatus.Cancelled);
            else turn.State = "\"ready\"";
            return ValueTask.CompletedTask;
        }
    }
}
