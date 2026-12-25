using System.Data.Common;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.ActorFoundation.TestSupport;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Postgres;
using Kernel.Runtime.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

// S7 (#4229): the PostgreSQL store as a host creates and serves it: the EF migrations, a Foundation with held requests and
// a PostgresPreviewHostedService answering through them. A held start is answered from its own turn and then runs a job; a timed job passes its deadline; a selected
// Terminate and Delete reach the roots, with workflow history beside them.
// A Terminate of a root whose timed job runs settles the job in its terminal commit, and a Delete retires it after.
// Deferred to the next slice, since the PostgreSQL root dispatch refuses both on every format today: output written after a
// job turn (it reaches only a caller whose delivery the turn consumed), and a Native workflow that ends Faulted (a root
// commits only Running, Finished, a timed-job timeout or a termination). Not carried yet: child Dispatch (the root
// dispatch refuses a child start) and self-sends and timers (Delay), which do not compose with timed jobs yet.
internal static class PostgresShippedFormatChecks
{
    private const string Node = "shipped-node";
    private const long RequestTimeout = 20_000;
    private static readonly string[] Outcomes = ["200", SendHttpRequest.TimeoutOutcome, SendHttpRequest.DoneOutcome, SendHttpRequest.FailedOutcome];

    internal static async Task<int> RunAsync(bool inBatch = false)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        var stop = deadline.Token;
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Supply a fresh PostgreSQL preview database.");
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
        KernelDb Open() => PostgresPreviewHosting.CreateShippedContext(options, WorkflowActor.WorkflowActor.ActorType, protectsStarts: false);
        await using (var db = Open())
            Require(await PostgresFixtureDatabase.IsEmptyAsync(db, stop), "the shipped-format check uses an empty PostgreSQL database");
        await CheckStartupWithActiveReadersAsync(connection, stop);
        var store = new EfStore(Open, postgres: true, fenceInBatch: inBatch);
        await ProductStore.PrepareAsync(Open, stop);
        await ProductStore.PrepareAsync(Open, stop);
        Require(true, "the shipped schema and its workflow history install, and install again over themselves");
        await CheckNoTriggersAsync(Open, stop);
        await CheckFormatMarkerAsync(Open, store, stop);
        await CheckFormatLockAsync(Open, stop);

        var registry = new WorkflowRegistry()
            // Answers its caller from the start's own turn, then runs a job.
            .Add(Wf.Workflow("answer-then-fetch", TestWf.Sequence("main",
                PrototypeHttp.Respond("accepted", "accepted", 202),
                TestWf.Http("send", "https://partner.example/ok", expectedStatusCodes: [200]),
                Wf.Set("fetched", "outcome", Binding.Result("send", "StatusCode")))))
            .Add(Records("stuck", TestWf.Http("send", "https://partner.example/stuck", timeout: TimeSpan.FromMilliseconds(400))))
            .Add(Wf.Workflow("delayed", TestWf.Sequence("main", TestWf.Delay("pause", 300L), Wf.Set("after", "outcome", "delayed"))))
            .Add(Wf.Workflow("long-fetch", TestWf.Sequence("main",
                TestWf.Http("send", "https://partner.example/stuck", timeout: TimeSpan.FromSeconds(60)), TestWf.WriteLine("after", "after"))))
            .Add(Wf.Workflow("waits", TestWf.Sequence("main",
                Wf.Node<PostgresHeldDirectChecks.ApprovalSignal>("approve"),
                TestWf.WriteLine("approved", "approved"))));
        var partner = new Partner();
        var actor = new WorkflowActor.WorkflowActor([new NativeExecutionModel(registry,
            new NativeExecutionOptions().WithHttp(new NativeHttpOptions { Client = new HttpClient(partner) }))]);
        var foundation = await PostgresPreviewHosting.OpenFoundationAsync(Open, WorkflowActor.WorkflowActor.ActorType,
            PostgresPreviewHosting.CreateRequests(Open, Node, WorkflowActor.WorkflowActor.ActorType), cancellationToken: stop);
        var clock = new PostgresRootAdmission(Open, TimeSpan.FromHours(1));
        var scope = EmbeddedTenant.Bind("shipped");
        var operators = ProductStore.OpenIngress(Open, WorkflowActor.WorkflowActor.ActorType,
            (bound, _) => ReferenceEquals(bound, scope), (bound, _) => ReferenceEquals(bound, scope));
        await store.PrepareOwnerAsync(stop);
        store.BindWorkerNode();
        var waiting = await StartAsync("waits", "waits-1");
        var waitingActor = (await clock.ResolveAsync(scope.Tenant, waiting.Id, stop))!.Id;
        Require((await store.LoadAsync([waitingActor, waitingActor], stop)).Count == 0,
            "a batched PostgreSQL worker load recognizes a pending life without a checkpoint");
        try
        {
            await store.LoadAsync([waitingActor, InstanceRef.In(0, "unadmitted").Id], stop);
            throw new InvalidOperationException("A batched PostgreSQL worker load accepted an actor without a birth.");
        }
        catch (NotSupportedException)
        {
            Require(true, "a batched PostgreSQL worker load refuses an actor without a birth");
        }
        var neighbor = await StartAsync("waits", "seen-neighbor");
        var neighborActor = (await clock.ResolveAsync(scope.Tenant, neighbor.Id, stop))!.Id;
        await CheckCreatorWitnessRollbackAsync(Open, store, scope.Tenant, waiting.Id, waitingActor, stop);
        await CheckRootTrialTakeoverAsync(Open, store, waitingActor, neighborActor, stop);
        var escalated = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var service = new PostgresPreviewHostedService(Open, Node, actor, message => escalated.TrySetResult(message),
            new() { PollInterval = TimeSpan.FromMilliseconds(20) }, requests: foundation.Requests)
            .WithJobs(scope.Tenant, actor);
        await service.StartAsync(stop);
        Contract.ActorRef retainedAcrossExtension;
        try
        {
            // A held start answered from its own turn; the job it runs afterwards settles and the root finishes.
            var accepted = await foundation.RequestAsync(scope, new Contract.Target.Start(Start("answer-then-fetch")), "answer-1",
                Contract.Kinds.Start, null, null, new(null, await clock.ReadReplyTimeAsync(stop) + RequestTimeout), stop);
            Require(accepted is { Error: null, Channel: "response", Item: JsonNode item } && Values.To<HttpResponse>(item) is { StatusCode: 202 },
                "a held start is answered with the response its first turn writes");
            var answered = await RootOfAsync("answer-then-fetch", "answer-1");
            var fetched = await SettledAsync(answered);
            Require(fetched is { Status: InstanceStatus.Finished } && Variable(fetched, "outcome") == "200" && partner.Calls("/ok") == 1,
                "its SendHttpRequest job runs after the answer, settles, and the root commits Finished");
            var retention = (Contract.IActorRetentionReads)foundation;
            var keep = new Contract.ActorRetentionWindows();
            var expire = new Contract.ActorRetentionWindows(Finished: TimeSpan.Zero);
            var fetchedActor = fetched!.Actor.Id;
            var terminalAt = fetched.TerminalAt!.Value;
            var definition = (await foundation.GetAsync(scope, answered, stop))!.Header.Labels["definition"];
            var quote = await retention.ReadRetentionQuoteAsync(scope, WorkflowActor.WorkflowActor.ActorType, keep, expire,
                new("definition", definition), cancellationToken: stop);
            Require(quote.NewlyEligible == 1 && quote.AsOf >= terminalAt,
                "the PostgreSQL retention quote counts the exact projected terminal definition");
            Require(await retention.ReadRetentionQuoteAsync(scope, WorkflowActor.WorkflowActor.ActorType,
                expire with { Finished = TimeSpan.FromTicks(1) }, expire, asOf: terminalAt, cancellationToken: stop) ==
                new Contract.ActorRetentionQuote(1, terminalAt) &&
                await retention.ReadRetentionQuoteAsync(scope, WorkflowActor.WorkflowActor.ActorType, expire, keep, cancellationToken: stop) is { NewlyEligible: 0 },
                "the PostgreSQL retention quote compares both windows at one clock and excludes extensions");
            Require(await retention.ReadRetentionQuoteAsync(ContractScopes.Bind("other-retention-tenant"), WorkflowActor.WorkflowActor.ActorType,
                keep, expire, cancellationToken: stop) is { NewlyEligible: 0 } &&
                await retention.ReadRetentionQuoteAsync(scope, "WORKFLOW", keep, expire, cancellationToken: stop) is { NewlyEligible: 0 },
                "the PostgreSQL quote returns zero for an unmatched tenant or ordinal actor type");
            await RetentionPolicyChecks.CheckAsync(foundation, scope, ContractScopes.Bind("other-retention-tenant"), Open, terminalAt, stop);
            // A timed job that passes its deadline settles on the Timeout outcome.
            var stuck = (await foundation.SendAsync(scope, new Contract.Target.Start(Start("stuck")), "stuck-1", Contract.Kinds.Start,
                cancellationToken: stop)).Actor!.Value;
            var timedOut = await SettledAsync(stuck);
            retainedAcrossExtension = stuck;
            Require(timedOut is { Status: InstanceStatus.Finished } && Variable(timedOut, "outcome") == SendHttpRequest.TimeoutOutcome,
                "a timed job that passes its deadline settles on Timeout and the root finishes");


            // A Terminate of a root whose timed job is running ends it Cancelled with nothing of it left pending; a Delete
            // then retires it.
            partner.Reset();
            await TerminateAndDeleteAsync("long-fetch", "long-fetch-1", "a root whose timed SendHttpRequest job is running",
                async () => { while (partner.Calls("/stuck") == 0) await Task.Delay(20, stop); });


            // A selected Terminate of a running root.
            await RunningAsync(waiting);
            Require((await store.LoadAsync([waitingActor, fetchedActor, waitingActor], stop)) is
                [{ Status: InstanceStatus.Running } live, { Status: InstanceStatus.Finished } ended] &&
                live.Id == waitingActor && live.FoundationDispatchHeader?.Reference == waiting.Id &&
                ended.Id == fetchedActor && ended.FoundationDispatchHeader?.Reference == answered.Id,
                "one batched PostgreSQL worker load restores exact checkpoints in distinct request order");
            var running = (await foundation.GetAsync(scope, waiting, stop))!;
            Require((await operators.SendAsync(scope, new Contract.Target.Ref(waiting), "terminate-1", Contract.Kinds.Terminate,
                    JsonSerializer.Serialize(new Contract.OperatorCommand(running.Selection)), cancellationToken: stop)).Outcome ==
                Contract.AdmissionOutcome.Accepted, "a selected Terminate of the running root is admitted");
            Require(await SettledAsync(waiting) is { Status: InstanceStatus.Cancelled }, "the node ends the terminated root Cancelled");

            // A selected Delete of a finished root retires it, and its history row goes with it.
            var finished = (await foundation.GetAsync(scope, answered, stop))!;
            Require(await HistoryRowsAsync(answered) == 1, "workflow history lists the finished root");
            Require((await operators.SendAsync(scope, new Contract.Target.Ref(answered), "delete-1", Contract.Kinds.Delete,
                    JsonSerializer.Serialize(new Contract.OperatorCommand(finished.Selection)), cancellationToken: stop)).Outcome ==
                Contract.AdmissionOutcome.Accepted, "a selected Delete of the finished root is admitted");
            for (var attempt = 0; await store.ReadFirstRootAsync(scope.Tenant, answered.Id, stop) is not null; attempt++)
            {
                if (attempt == 250) throw new InvalidOperationException("The deleted root was not retired.");
                await Task.Delay(20, stop);
            }
            Require(await HistoryRowsAsync(answered) == 0 && await foundation.GetAsync(scope, answered, stop) is null,
                "the node retires the deleted root, and its history row goes with it");
            Require((await store.LoadAsync([fetchedActor], stop)).Count == 0,
                "a retired PostgreSQL life retains its birth but has no worker checkpoint");

            Require(!escalated.Task.IsCompleted && service.LastError is null, "the node ran on the shipped format without a fault");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
        var retainedImage = (await store.ReadFirstRootAsync(scope.Tenant, retainedAcrossExtension.Id, stop))!;
        var selection = (await foundation.GetAsync(scope, retainedAcrossExtension, stop))!.Selection!;
        await RetentionPolicyChecks.CheckPendingAcrossExtensionAsync(foundation, scope, retainedImage, Open,
            () => foundation.AdmitRetentionDeleteAsync(scope, retainedAcrossExtension, selection, stop),
            freshOwner: async check =>
            {
                const string successor = "shipped-retention-successor";
                var replies = PostgresPreviewHosting.CreateRequests(Open, successor, WorkflowActor.WorkflowActor.ActorType);
                await using var restart = await PostgresPreviewHosting.StartAsync(Open, successor, actor,
                    error => throw new InvalidOperationException(error), new() { PollInterval = TimeSpan.FromMilliseconds(20) }, stop,
                    onFault: null, replies, fenceInBatch: inBatch, retentionWindow: static _ => TimeSpan.Zero,
                    jobWorkers: CheckJobWorkers.For(scope.Tenant, actor));
                await check();
                await restart.StopAsync(stop);
            }, extended: new(), stop);
        await CheckQueuedCreatorRecoveryAsync(Open, store, inBatch, stop);
        await CheckLargeStartsAsync(Open, scope, foundation, stop);
        return 0;

        async Task<Contract.ActorRef> StartAsync(string workflow, string id) =>
            (await foundation.SendAsync(scope, new Contract.Target.Start(Start(workflow)), id, Contract.Kinds.Start, cancellationToken: stop)).Actor!.Value;

        async Task TerminateAndDeleteAsync(string workflow, string id, string what, Func<Task>? ready = null)
        {
            var root = await StartAsync(workflow, id);
            var running = await RunningImageAsync(root);
            if (ready is not null) await ready();
            var view = (await foundation.GetAsync(scope, root, stop))!;
            Require((await operators.SendAsync(scope, new Contract.Target.Ref(root), "terminate-" + id, Contract.Kinds.Terminate,
                    JsonSerializer.Serialize(new Contract.OperatorCommand(view.Selection)), cancellationToken: stop)).Outcome ==
                Contract.AdmissionOutcome.Accepted, $"a selected Terminate of {what} is admitted");
            var ended = await SettledAsync(root);
            Require(ended is { Status: InstanceStatus.Cancelled } && await PendingAsync(running.Actor.Id) == 0,
                $"the Terminate ends {what} Cancelled with nothing of it pending ({ended?.Status}, {await PendingAsync(running.Actor.Id)} pending)");
            var cancelled = (await foundation.GetAsync(scope, root, stop))!;
            Require((await operators.SendAsync(scope, new Contract.Target.Ref(root), "delete-" + id, Contract.Kinds.Delete,
                    JsonSerializer.Serialize(new Contract.OperatorCommand(cancelled.Selection)), cancellationToken: stop)).Outcome ==
                Contract.AdmissionOutcome.Accepted, $"a selected Delete of {what}, terminated, is admitted");
            for (var attempt = 0; await store.ReadFirstRootAsync(scope.Tenant, root.Id, stop) is not null; attempt++)
            {
                if (attempt == 250) throw new InvalidOperationException($"The deleted {what} was not retired.");
                await Task.Delay(20, stop);
            }
            Require(true, $"the Delete retires {what}");
        }

        async Task<EfStore.RootImage> RunningImageAsync(Contract.ActorRef root)
        {
            for (var attempt = 0; ; attempt++)
            {
                if (await store.ReadFirstRootAsync(scope.Tenant, root.Id, stop) is { Status: InstanceStatus.Running } image) return image;
                if (attempt == 250) throw new InvalidOperationException("The root did not commit Running.");
                await Task.Delay(20, stop);
            }
        }

        async Task<int> PendingAsync(string actorId)
        {
            await using var db = Open();
            return await db.Database.SqlQuery<int>($"""
                SELECT count(*)::integer AS "Value" FROM "elsa_engine_message" WHERE "Target" = {actorId} AND NOT "Done"
                """).SingleAsync(stop);
        }

        // A start's repeat names the root its operation started.
        async Task<Contract.ActorRef> RootOfAsync(string workflow, string id) =>
            (await foundation.SendAsync(scope, new Contract.Target.Start(Start(workflow)), id, Contract.Kinds.Start, cancellationToken: stop)) is
                { Outcome: Contract.AdmissionOutcome.Duplicate, Actor: { } root } ? root : throw new InvalidOperationException($"'{id}' started no root.");

        async Task<EfStore.RootImage?> SettledAsync(Contract.ActorRef root)
        {
            for (var attempt = 0; attempt < 500; attempt++)
            {
                if (await store.ReadFirstRootAsync(scope.Tenant, root.Id, stop) is { Status: not InstanceStatus.Running } done) return done;
                await Task.Delay(20, stop);
            }
            return await store.ReadFirstRootAsync(scope.Tenant, root.Id, stop);
        }

        async Task RunningAsync(Contract.ActorRef root)
        {
            for (var attempt = 0; await store.ReadFirstRootAsync(scope.Tenant, root.Id, stop) is not { Status: InstanceStatus.Running }; attempt++)
            {
                if (attempt == 250) throw new InvalidOperationException("The waiting root did not commit.");
                await Task.Delay(20, stop);
            }
        }

        async Task<int> HistoryRowsAsync(Contract.ActorRef root)
        {
            await using var db = Open();
            return await db.Database.SqlQuery<int>($"""
                SELECT count(*)::integer AS "Value" FROM "FoundationWorkflowHistory" WHERE "Tenant" = {scope.Tenant} AND "Reference" = {root.Id}
                """).SingleAsync(stop);
        }
    }

    private static async Task CheckStartupWithActiveReadersAsync(string connection, CancellationToken token)
    {
        // The suite starts with an empty database. Use a separate schema so the public installer can use
        // its usual partition count and the remaining checks can still create their one-partition store.
        var schema = "kernel_startup_fixture_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(connection);
        await admin.OpenAsync(token);
        await using var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin);
        await create.ExecuteNonQueryAsync(token);
        try
        {
            var fixture = new NpgsqlConnectionStringBuilder(connection) { SearchPath = schema, Pooling = false };
            var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(fixture.ConnectionString).Options;
            const string actorType = WorkflowActor.WorkflowActor.ActorType;
            await ProductStore.PrepareAsync(() => PostgresPreviewHosting.CreateShippedContext(options, actorType, protectsStarts: false), token, Defaults.ServerPartitions);
            await using var context = PostgresPreviewHosting.CreateShippedContext(options, actorType, protectsStarts: false);
            await using (var activity = await context.Database.BeginTransactionAsync(token))
            {
                await context.Database.ExecuteSqlRawAsync("""
                    LOCK TABLE "elsa_engine_actor_list", "elsa_engine_actor" IN ACCESS SHARE MODE;
                    LOCK TABLE "elsa_engine_partition", "elsa_engine_reference_issuer", "elsa_engine_root", "elsa_engine_subscription",
                        "elsa_engine_event_start_slot", "elsa_engine_event_publication" IN ROW EXCLUSIVE MODE;
                    """, token);
                using var restart = CancellationTokenSource.CreateLinkedTokenSource(token);
                restart.CancelAfter(TimeSpan.FromSeconds(10));
                await ProductStore.PrepareAsync(() => PostgresPreviewHosting.CreateShippedContext(options, actorType, protectsStarts: false), restart.Token, Defaults.ServerPartitions);
                Require(true, "same-version startup verifies the shipped store while active readers and writers hold its tables");
            }
            await context.Database.ExecuteSqlRawAsync("""DELETE FROM "elsa_engine_public_event_host" """, token);
            try
            {
                await ProductStore.PrepareAsync(() => PostgresPreviewHosting.CreateShippedContext(options, actorType, protectsStarts: false), token, Defaults.ServerPartitions);
                throw new InvalidOperationException("Startup accepted a store without its Event host row.");
            }
            catch (StoreFormatException) { Require(true, "same-version startup refuses a missing Event host singleton"); }
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", admin);
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private static async Task CheckQueuedCreatorRecoveryAsync(Func<KernelDb> open, EfStore store, bool inBatch, CancellationToken token)
    {
        var actor = new QueuedCreatorActor();
        var scope = EmbeddedTenant.Bind("shipped");
        const string node = "queued-creator-owner";
        var requests = PostgresPreviewHosting.CreateRequests(open, node, actor.Type);
        var foundation = await PostgresPreviewHosting.OpenFoundationWithOperatorsAsync(open, actor.Type,
            (bound, _, kind) => ReferenceEquals(bound, scope) && kind == Contract.Kinds.Recover, requests, cancellationToken: token);
        await using var owner = await PostgresPreviewHosting.StartAsync(open, node, actor,
            reason => throw new InvalidOperationException(reason), new LoopOptions { PollInterval = TimeSpan.FromMilliseconds(20) },
            token, onFault: null, replies: requests, fenceInBatch: inBatch,
            jobWorkers: CheckJobWorkers.For(scope.Tenant, actor));

        async Task<Contract.Admission> StartAsync(string id) =>
            await foundation.SendAsync(scope, new Contract.Target.Start(new(actor.Type, id)), id, Contract.Kinds.Start, cancellationToken: token);
        var started = await StartAsync("queued-start");
        Require(started is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null },
            "the shipped provider admits the queued creator");
        var actorRef = started.Actor!.Value;
        var parked = await WaitForRevisionAsync(actorRef, 1);
        Require(parked is { Status: InstanceStatus.Faulted, ParkAt: not null, State: null },
            "the ordinary creator faults before its first state");
        var selection = (await foundation.GetAsync(scope, actorRef, token))!.Selection;
        Require(await foundation.SendAsync(scope, new Contract.Target.Ref(actorRef), "recover-queued-creator", Contract.Kinds.Recover,
            JsonSerializer.Serialize(new Contract.OperatorCommand(selection)), cancellationToken: token) is { Outcome: Contract.AdmissionOutcome.Accepted },
            "the exact queued creator Park admits Recover");
        Require(await WaitForRevisionAsync(actorRef, 2) is { Status: InstanceStatus.Running, ParkAt: null },
            "the queued creator uses the actor's recovery plan in the shared inline-capable format");
        await using var db = open();
        Require(!await db.Messages.AnyAsync(row => row.Target == parked.Actor.Id && row.InboxScope == 0, token) &&
            await StartAsync("queued-start") is { Outcome: Contract.AdmissionOutcome.Duplicate, Actor: var duplicate } && duplicate == actorRef,
            "queued recovery clears the creator while retaining the original receipt");

        var nullableStart = await StartAsync("save-null");
        var nullable = nullableStart.Actor!.Value;
        Require(await WaitForRevisionAsync(nullable, 1) is { Status: InstanceStatus.Running, State: null },
            "the ordinary creator can commit a null state before later inputs");
        Require(await foundation.SendAsync(scope, new Contract.Target.Ref(nullable), "fault-later", "fail", cancellationToken: token) is
            { Outcome: Contract.AdmissionOutcome.Accepted }, "a later input is admitted against the null checkpoint");
        Require(await WaitForRevisionAsync(nullable, 2) is { Status: InstanceStatus.Faulted, ParkAt: not null, State: null },
            "a later failure can park the same null checkpoint");
        var later = (await foundation.GetAsync(scope, nullable, token))!.Selection;
        Require(await foundation.SendAsync(scope, new Contract.Target.Ref(nullable), "recover-later", Contract.Kinds.Recover,
            JsonSerializer.Serialize(new Contract.OperatorCommand(later)), cancellationToken: token) is { Outcome: Contract.AdmissionOutcome.Accepted },
            "the later null-state Park admits Recover");
        Require(await WaitForRevisionAsync(nullable, 3) is { Status: InstanceStatus.Running, ParkAt: null },
            "a later null checkpoint uses its ordinary recovery plan");

        async Task<EfStore.RootImage> WaitForRevisionAsync(Contract.ActorRef reference, long revision)
        {
            while (true)
            {
                if (await store.ReadFirstRootAsync(scope.Tenant, reference.Id, token) is { } row && row.Revision >= revision)
                    return row;
                await Task.Delay(20, token);
            }
        }
    }

    private sealed class QueuedCreatorActor : Contract.IActorType
    {
        public string Type => WorkflowActor.WorkflowActor.ActorType;
        public bool Withholds(Contract.ActorHeader header) => false;
        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken cancellationToken)
        {
            if (turn.Header.TypeData == "save-null" && turn.Inbox is [{ Kind: Contract.Kinds.Start }])
                return ValueTask.CompletedTask;
            throw new InvalidOperationException("The queued fixture faults without changing state.");
        }
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The queued fixture has no jobs.");
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
    }

    // The rules live in C# (#7095), so an installed store has none of the engine's own triggers or functions.
    private static async Task CheckNoTriggersAsync(Func<KernelDb> open, CancellationToken token)
    {
        await using var db = open();
        var installed = await db.Database.SqlQueryRaw<string>("""
            SELECT t.tgname::text AS "Value" FROM pg_catalog.pg_trigger t JOIN pg_catalog.pg_class c ON c.oid = t.tgrelid
            WHERE NOT t.tgisinternal AND c.relnamespace = pg_catalog.current_schema()::regnamespace
            UNION ALL
            SELECT p.proname::text FROM pg_catalog.pg_proc p
            WHERE p.pronamespace = pg_catalog.current_schema()::regnamespace AND p.prorettype = 'trigger'::regtype
            """).ToListAsync(token);
        Require(installed.Count == 0, $"the shipped PostgreSQL store has no triggers and no trigger functions ({string.Join(", ", installed)})");
    }

    private static async Task CheckFormatMarkerAsync(Func<KernelDb> open, EfStore store, CancellationToken token)
    {
        await using var db = open();
        var expected = await db.StoreVersions.AsNoTracking().SingleAsync(token);
        var marker = db.StoreVersions.Where(row => row.Id == expected.Id);
        Require(await marker.ExecuteDeleteAsync(token) == 1, "a new PostgreSQL store has one format marker");
        await RequireMarkerRefusedAsync(db, "PostgreSQL refuses a store without its format marker", token);
        db.StoreVersions.Add(expected);
        await db.SaveChangesAsync(token);
        await marker.ExecuteUpdateAsync(row => row.SetProperty(x => x.MessageProtocol, expected.MessageProtocol + 1), token);
        try
        {
            await RequireMarkerRefusedAsync(db, "PostgreSQL refuses a store of another format", token);
            await RefusesFormatAsync(() => store.PartitionCountAsync(token).AsTask());
            await RefusesFormatAsync(() => store.ReadRootActorAsync("tenant", "missing", token));
            await RefusesFormatAsync(() => store.ReadRootActorListAsync("tenant", new(), default, 1, token));
            await RefusesFormatAsync(() => store.ReadRootRetentionQuoteAsync("tenant", "workflow", new(), new(), null, null, token));
            await RefusesFormatAsync(() => store.ReadRootRetentionPolicyAsync(ContractScopes.Bind("tenant"), "workflow", token));
            await RefusesFormatAsync(() => store.TryApplyRootRetentionPolicyAsync(ContractScopes.Bind("tenant"), "workflow", 0, new(), 0, confirmation: null, token));
            await RefusesFormatAsync(() => store.ReadRootJournalAsync("tenant", "missing", 1, 1, token));
            await RefusesFormatAsync(() => store.ReadRootInboxAsync("tenant", "missing", 0, "", 1, token));
            await RefusesFormatAsync(() => store.ReadRootWorkflowHistoryAsync("tenant", "type", null, null, null, null, null, null, 1, token));
            Require(true, "the owner and all shipped snapshot readers refuse a store of another format");
        }
        finally
        {
            await marker.ExecuteUpdateAsync(row => row.SetProperty(x => x.MessageProtocol, expected.MessageProtocol), token);
        }

        // An operation that waits for the format lock must see the format committed by the locker.
        await using var advancing = open();
        await using var advance = await advancing.Database.BeginTransactionAsync(token);
        await TakeMigrationLockAsync(advancing, token);
        await advancing.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_store_version" SET "MessageProtocol" = {expected.MessageProtocol + 1}
            WHERE "Id" = {expected.Id}
            """, token);
        var blocker = ((NpgsqlConnection)advancing.Database.GetDbConnection()).ProcessID;
        var waiting = store.PartitionCountAsync(token).AsTask();
        while (!waiting.IsCompleted && !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM pg_stat_activity
                WHERE datname = current_database() AND {blocker} = ANY(pg_blocking_pids(pid))) AS "Value"
            """).SingleAsync(token))
            await Task.Delay(20, token);
        Require(!waiting.IsCompleted, "the operation waits for the PostgreSQL format lock");
        await advance.CommitAsync(token);
        try
        {
            await RefusesFormatAsync(() => waiting);
            Require(true, "the operation sees the new format after its format lock wait");
        }
        finally
        {
            await marker.ExecuteUpdateAsync(row => row.SetProperty(x => x.MessageProtocol, expected.MessageProtocol), token);
        }

        static async Task RefusesFormatAsync(Func<Task> query)
        {
            try { await query(); }
            catch (StoreFormatException) { return; }
            throw new InvalidOperationException("The query accepted a store of another format.");
        }
    }

    // What a migration that changes the format marker does first. It locks the marker table's store out of every pinned
    // operation: the advisory lock for those at READ COMMITTED, the marker row for those at a stricter level.
    private static Task TakeMigrationLockAsync(KernelDb db, CancellationToken token) => db.Database.ExecuteSqlRawAsync("""
        SELECT pg_advisory_xact_lock(48602346, ('"elsa_engine_store_version"'::regclass::oid::bigint - 2147483648)::integer);
        SELECT 1 FROM "elsa_engine_store_version" FOR UPDATE;
        """, token);

    // A pinned operation at READ COMMITTED and a migration exclude each other through the advisory format lock. The
    // operation holds no row lock, so a read takes no transaction id. A stricter isolation level keeps the row locks.
    private static async Task CheckFormatLockAsync(Func<KernelDb> open, CancellationToken token)
    {
        await using var observer = open();
        await using var working = open();
        await using var migrating = open();
        await using (var migration = await migrating.Database.BeginTransactionAsync(token))
        {
            await using (var held = await EfStore.BeginPinnedRootOperationAsync(working, token))
            {
                Require(await working.Database.SqlQueryRaw<bool>(
                        """SELECT pg_catalog.txid_current_if_assigned() IS NULL AS "Value" """).SingleAsync(token),
                    "a pinned read takes no transaction id for its format lock");
                var locking = TakeMigrationLockAsync(migrating, token);
                await BlockedByAsync(locking, migrating, working);
                Require(!locking.IsCompleted, "a migration waits for a pinned operation in flight");
                await held!.CommitAsync(token);
                await locking;
            }
            await using var next = open();
            await using var waiting = await next.Database.BeginTransactionAsync(token);
            var pinning = RootAdmissionStatements.For(next).LockFormatAsync(next, token);
            await BlockedByAsync(pinning, next, migrating);
            Require(!pinning.IsCompleted, "a pinned operation waits for a running migration");
            await migration.CommitAsync(token);
            await pinning;
        }

        await using (var migration = await migrating.Database.BeginTransactionAsync(token))
        {
            await TakeMigrationLockAsync(migrating, token);
            await using var strict = open();
            await using var snapshot = await strict.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token);
            var pinning = RootAdmissionStatements.For(strict).LockFormatAsync(strict, token);
            await BlockedByAsync(pinning, strict, migrating);
            Require(!pinning.IsCompleted, "a REPEATABLE READ operation waits for a running migration on the marker rows");
            await migration.RollbackAsync(token);
            await pinning;
            Require(await strict.Database.SqlQueryRaw<bool>(
                    """SELECT pg_catalog.txid_current_if_assigned() IS NOT NULL AS "Value" """).SingleAsync(token),
                "a REPEATABLE READ operation keeps the marker row locks");
        }

        // Returns when this waiter's session is blocked by that blocker's. A waiter that failed reports its own error.
        async Task BlockedByAsync(Task waiter, KernelDb waiting, KernelDb blocker)
        {
            var (waitingPid, blockerPid) = (((NpgsqlConnection)waiting.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)blocker.Database.GetDbConnection()).ProcessID);
            while (!waiter.IsCompleted && !await observer.Database.SqlQuery<bool>(
                $"""SELECT {blockerPid} = ANY(pg_catalog.pg_blocking_pids({waitingPid})) AS "Value" """).SingleAsync(token))
                await Task.Delay(20, token);
            if (waiter.IsFaulted) await waiter;
        }
    }

    private static async Task CheckCreatorWitnessRollbackAsync(Func<KernelDb> open, EfStore store, string tenant,
        string reference, string actor, CancellationToken token)
    {
        var leaseTime = TimeSpan.FromSeconds(15);
        var partition = new InstanceRef(actor).Partition;
        var lease = await store.TakeAsync(partition, "creator-witness-owner", leaseTime, token)
            ?? throw new InvalidOperationException("The creator-witness fixture could not take its partition.");
        IOwnerPollLookups ownerRead = store;
        var projected = await ownerRead.PollLookupsAsync([lease.For(partition)], TimeSpan.Zero, 8, _ => [actor], token);
        Require(projected.Lookups is [{ Row: null } lookup] && lookup.Requested == actor && lookup.Canonical == actor,
            "the pinned owner poll projects exact absence for a pending birth");
        var failed = await ownerRead.PollLookupsAsync([lease.For(partition)], TimeSpan.Zero, 8,
            _ => [actor, InstanceRef.In(partition, "unadmitted").Id], token);
        Require(failed.Lookups is null && failed.Poll.Messages.Select(row => (row.Seq, row.Message)).SequenceEqual(projected.Poll.Messages.Select(row => (row.Seq, row.Message))),
            "an unknown speculative lookup discards its projection and preserves the inbox page");
        var admitted = projected.Poll.Messages.Single(item => item.Message.Target.Id == actor);
        var creator = admitted.Message;
        Require(admitted.RootCreator is { } witness && ReferenceEquals(witness.Envelope, creator),
            "the PostgreSQL poll issues a witness for its exact admitted creator");

        var start = creator.Start!;
        var header = new FoundationHeaderChange(start.Definition, new Dictionary<string, string>());
        var row = new InstanceRow(actor, start.Model, start.Definition, InstanceStatus.Running, "null", 1, null,
            History: start.History, StateVersion: 1, Creation: 1, StartIntent: CreationProtocol.Fingerprint(start, creator.Kind, creator.Payload))
        {
            NextJobGeneration = 0,
            FoundationDispatchHeader = new(tenant, reference, header)
        };
        var turn = new TurnCommit(actor, row, null, [creator.InboxKey], [], [], [], [], "[]")
            { Header = header, RootCreator = admitted.RootCreator };
        var batch = new CommitBatch(partition, lease.Epoch, lease.Position, leaseTime, false, [turn], [], []);

        // The birth fingerprint omits the reply route. Drift after the poll must reach the full envelope comparison.
        await using var db = open();
        var source = db.Messages.Where(message => message.Partition == partition && message.Target == actor && message.InboxScope == 0);
        var changedRoute = ReplyTo.Of("creator-witness-owner", "changed-registration", long.MaxValue);
        Require(await source.ExecuteUpdateAsync(update => update.SetProperty(message => message.ReplyTo, changedRoute), token) == 1,
            "the creator's persisted route changes after the poll");
        var refused = await store.CommitAsync(batch, token);
        Require(!refused.Landed &&
            await source.AnyAsync(message => message.Id == creator.InboxKey.Id && !message.Done && message.ReplyTo == changedRoute, token) &&
            !await db.Instances.AnyAsync(instance => instance.Id == actor, token) &&
            !await db.Journal.AnyAsync(entry => entry.Instance == actor, token) &&
            await db.Partitions.Where(part => part.Id == partition).Select(part => part.Position).SingleAsync(token) == lease.Position,
            "a drifted polled creator rolls back the checkpoint, journal, message deletion and fence position");
        await source.ExecuteUpdateAsync(update => update.SetProperty(message => message.ReplyTo, creator.ReplyTo), token);
        await store.ReleaseAsync(partition, lease.Epoch, token);
    }

    private static async Task CheckRootTrialTakeoverAsync(Func<KernelDb> open, EfStore store, string actor, string neighbor,
        CancellationToken token)
    {
        const string departing = "trial-mark-departing";
        var span = TimeSpan.FromSeconds(15);
        var partition = new InstanceRef(actor).Partition;
        var lease = await store.TakeAsync(partition, departing, span, token)
            ?? throw new InvalidOperationException("The trial fixture could not take its partition.");
        InboxKey trial = new("root:" + actor), seen = new("root:" + neighbor);
        var batch = new CommitBatch(partition, lease.Epoch, lease.Position, span, false, [], [seen], [trial]);
        Require((await store.CommitAsync(batch, token)).Landed, "the exact PostgreSQL owner durably marks one trial and its seen neighbor");
        await using var db = open();
        var marked = await ReadMarksAsync();
        Require(marked[actor].Trial == lease.Epoch && marked[actor].Seen == lease.Epoch && marked[actor].Attempts == 0 &&
            marked[neighbor].Seen == lease.Epoch && marked[neighbor].Trial == 0 && marked[neighbor].Attempts == 0,
            "the landed mark charges neither actor before an owner dies");
        var stalePosition = await store.CommitAsync(batch with { Position = lease.Position + 1, Trial = [seen], Seen = [] }, token);
        var afterStalePosition = await ReadMarksAsync();
        Require(!stalePosition.Landed && afterStalePosition[actor].Trial == lease.Epoch && afterStalePosition[neighbor].Trial == 0,
            "the mark-only fence rejects a stale position without marking a new Trial");
        await db.Nodes.Where(node => node.Id == departing).ExecuteUpdateAsync(update => update.SetProperty(node => node.LeaseUntil, 0), token);
        var successor = await store.TakeAsync(partition, "trial-mark-successor", span, token)
            ?? throw new InvalidOperationException("The trial fixture could not replace the expired owner.");
        Require(!(await store.CommitAsync(batch with { Seen = [], Trial = [seen] }, token)).Landed,
            "a stale PostgreSQL owner cannot put its neighbor on trial");
        var replaced = await ReadMarksAsync();
        Require(successor.Epoch > lease.Epoch && replaced[actor].Attempts == 1 &&
            replaced[neighbor].Trial == 0 && replaced[neighbor].Attempts == 0,
            "a cold owner counts the expired trial exactly once and leaves its seen neighbor alone");
        await store.ReleaseAsync(partition, successor.Epoch, token);

        Task<Dictionary<string, MessageEntity>> ReadMarksAsync() => db.Messages.AsNoTracking()
            .Where(row => row.InboxScope == 0 && (row.Target == actor || row.Target == neighbor))
            .ToDictionaryAsync(row => row.Target, token);
    }

    // The receipt of a start refers to its birth, whatever the size of the input, and a start too large to store leaves neither.
    private static async Task CheckLargeStartsAsync(Func<KernelDb> open, Contract.BoundScope scope, Contract.IIngress ingress, CancellationToken token)
    {
        async Task<Contract.Admission> StartAsync(string id, string input) => await ingress.SendAsync(scope,
            new Contract.Target.Start(new(WorkflowActor.WorkflowActor.ActorType, "large", input)), id, Contract.Kinds.Start, cancellationToken: token);
        async Task<(int Receipts, int Births, int Messages)> CountAsync()
        {
            await using var db = open();
            return (await db.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM "elsa_engine_start_receipt" """).SingleAsync(token),
                await db.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM "elsa_engine_root" """).SingleAsync(token),
                await db.Messages.CountAsync(token));
        }

        var input = new string('x', 64 * 1024);
        // Within the limit as it is given, and six times as large once its zero characters are escaped.
        var tooLarge = new string('\0', 3 * 1024 * 1024);
        var before = await CountAsync();
        var started = await StartAsync("large-start", input);
        Require(started is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, "a start with a large input is admitted");
        Require(await StartAsync("large-start", input) is { Outcome: Contract.AdmissionOutcome.Duplicate, Actor: var again } && again == started.Actor &&
            await StartAsync("large-start", tooLarge) is { Outcome: Contract.AdmissionOutcome.Duplicate, Actor: var oversized } && oversized == started.Actor,
            "a repeat of a large start returns its root, also when the repeat itself is too large to store");
        Require(await StartAsync("too-large", tooLarge) is { Outcome: Contract.AdmissionOutcome.Refused }, "a start too large to store is refused");
        var after = await CountAsync();
        Require(after == (before.Receipts + 1, before.Births + 1, before.Messages + 1), "only the admitted start left rows");
    }

    private static async Task RequireMarkerRefusedAsync(KernelDb db, string description, CancellationToken stop)
    {
        try { await EfStore.RequireStoreVersionsAsync(db, stop); }
        catch (StoreFormatException) { Console.WriteLine($"ok {description}"); return; }
        throw new InvalidOperationException(description);
    }

    private static Contract.StartSpec Start(string workflow) => WorkflowActor.WorkflowActor.Start(NativeExecutionModel.Start(workflow));

    private static string? Variable(EfStore.RootImage image, string name) =>
        image.State is { } state && Json.Read<NativeState>(state).Variables.GetValueOrDefault(name) is JsonValue value ? value.ToString() : null;

    // A send, then one variable assignment per outcome, which names the outcome it followed.
    private static Workflow Records(string id, Node send) => Wf.Workflow(id, TestWf.Flowchart("flow",
        [send, .. Outcomes.Select(outcome => Wf.Set($"on-{outcome}", "outcome", outcome))],
        [.. Outcomes.Select(outcome => new Connection(send.Id, $"on-{outcome}", outcome))]));

    // The partner the jobs call: /ok answers, /stuck answers only when cancelled.
    private sealed class Partner : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> calls = new(StringComparer.Ordinal);

        internal int Calls(string path) => calls.GetValueOrDefault(path);

        internal void Reset() => calls.Clear();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            calls.AddOrUpdate(path, 1, (_, count) => count + 1);
            if (path == "/stuck") await Task.Delay(Timeout.Infinite, cancellationToken);
            return path == "/ok"
                ? new(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true}""", Encoding.UTF8, "application/json") }
                : new(HttpStatusCode.NotFound);
        }
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine($"ok {description}");
    }
}
