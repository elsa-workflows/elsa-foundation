using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.TestSupport;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.PostgreSql;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;
using PublicWorkflow = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static partial class KernelAuthoredEventChecks
{
    internal static async Task<int> RunAsync(string provider, bool inBatch)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = stop.Token;
        var scope = ContractScopes.Bind("authored-events");
        var other = ContractScopes.Bind("other");
        var registry = new WorkflowRegistry();
        registry.Add(NativeWaiter("native-wait", "Order"));
        registry.Add(NativeWaiter("other-case", "order"));
        registry.Add(NativeWaiter("overflow-wait", "overflow"));
        registry.Add(NativeWaiter("late", "miss"));
        registry.Add(Producer("publish", "Order", "first", "second"));
        registry.Add(Producer("empty", "miss", "before-wait"));
        registry.Add(NativeWaiter("rollback-wait", "rollback"));
        registry.Add(Wf.Workflow("detached-parent", TestWf.Dispatch("dispatch", "overflow-publish", wait: false)));
        registry.Add(Wf.Workflow("overflow-publish", TestWf.Sequence("root",
            TestWf.Publish("fits", "rollback", "must-never-deliver"),
            TestWf.Publish("too-large", "overflow", new string('\0', 3 * 1024 * 1024)))));
        var chart = ExecutableOf("chart-wait", "chart-wait", Node("chart", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new
            {
                startNodeId = "wait",
                connections = new[] { new { source = new { nodeId = "wait", port = "Done" }, target = new { nodeId = "seen" } } }
            }), slots: [Slot("Flowchart.Activities",
                Node("wait", Types.Event, [Literal("EventName", "Order", "String"), Literal("CanStartWorkflow", false, "Boolean")]),
                SetOutput("seen", "seen", Result("value", "wait", "Payload")))]));
        registry.Add(MapShipped(chart));
        var model = new PublicWorkflow([new NativeExecutionModel(registry, new FixtureNativeOptions { RunRegisteredLeaf = TestActivity.RunAsync })]);

        var directory = Directory.CreateTempSubdirectory("authored-events");
        try
        {
            var (open, ingress, reads, owner, _, _) = await OpenAsync(model, provider, Path.Combine(directory.FullName, "store.db"), inBatch, token);
            await using var owned = owner;
            var native = await StartAsync(scope, "native-wait", "native");
            var flowchart = await StartAsync(scope, "chart-wait", "flowchart");
            var wrongCase = await StartAsync(scope, "other-case", "case");
            var wrongTenant = await StartAsync(other, "native-wait", "cross-tenant");
            await UntilAsync(async () => await WaitCountAsync(scope, "Order") == 2 &&
                await WaitCountAsync(scope, "order") == 1 && await WaitCountAsync(other, "Order") == 1);
            Check(true, "Native and mapped Flowchart have committed exact ordinary waits before publication");

            var publisher = await StartAsync(scope, "publish", "publication");
            await UntilAsync(async () => (await ViewAsync(scope, publisher))?.Header.Status == Contract.ActorStatus.Finished);
            await CheckOutputAsync(native, "first");
            await CheckOutputAsync(flowchart, "first");
            Check((await ViewAsync(scope, wrongCase))?.Header.Status == Contract.ActorStatus.Running &&
                  (await ViewAsync(other, wrongTenant))?.Header.Status == Contract.ActorStatus.Running,
                "publication reaches both exact waiters in effect order and keeps other case and tenant waiting");

            var duplicate = await ingress.SendAsync(scope, new Contract.Target.Start(Spec("publish")), "publication", Contract.Kinds.Start,
                cancellationToken: token);
            await MatchedAsync(open, token);
            await using (var db = open())
            {
                var receipts = await db.Database.SqlQuery<string>($"""
                    SELECT "EventId" AS "Value" FROM "elsa_engine_event_publication"
                    WHERE "Tenant" = {scope.Tenant} AND "Key" = {"authored-events_event:Order"}
                    """).ToListAsync(token);
                Check(duplicate.Outcome == Contract.AdmissionOutcome.Duplicate && duplicate.Actor == publisher &&
                    receipts.Count == 2 && receipts.All(id => DurableKeyJson.Read<string>(id).StartsWith('~')),
                    "a replayed creator resolves to the same publisher and the two authored receipts have reserved stable IDs");
            }

            var empty = await StartAsync(scope, "empty", "no-wait");
            await UntilAsync(async () => (await ViewAsync(scope, empty))?.Header.Status == Contract.ActorStatus.Finished);
            var late = await StartAsync(scope, "late", "late-wait");
            await UntilAsync(async () => await WaitCountAsync(scope, "miss") == 1);
            Check((await ViewAsync(scope, late))?.Header.Status == Contract.ActorStatus.Running,
                "a completed publication with no eligible waits stays settled when an ordinary wait later registers");

            var overflowWaits = new List<Contract.ActorRef>();
            for (var i = 0; i < 3; i++) overflowWaits.Add(await StartAsync(scope, "overflow-wait", "overflow-" + i));
            var rolledBack = await StartAsync(scope, "rollback-wait", "rollback");
            await UntilAsync(async () => await WaitCountAsync(scope, "overflow") == 3 &&
                await WaitCountAsync(scope, "rollback") == 1);
            var oversized = await StartAsync(scope, "overflow-publish", "oversized");
            await CheckParkAndRollbackAsync(oversized);

            var issuingParent = await StartAsync(scope, "detached-parent", "detached");
            await UntilAsync(async () => (await ViewAsync(scope, issuingParent))?.Header.Status == Contract.ActorStatus.Finished);
            string? detached = null;
            await UntilAsync(async () =>
            {
                await using var db = open();
                detached = await db.Database.SqlQuery<string>($"""
                    SELECT child."Reference" AS "Value"
                    FROM "elsa_engine_actor" parent
                    JOIN "elsa_engine_message" creator ON creator."Sender" = parent."Id" AND creator."InboxScope" = 0
                        AND creator."Kind" = {Contract.Kinds.Start} AND creator."Done" AND creator."KeptBy" = 0
                    JOIN "elsa_engine_actor" child ON child."Id" = creator."Target" AND child."Partition" = creator."Partition"
                    WHERE parent."Reference" = {issuingParent.Id} AND parent."Tenant" = {scope.Tenant}
                        AND child."Tenant" = parent."Tenant" AND child."Parent" IS NULL
                        AND child."ParkAt" IS NOT NULL
                    """).SingleOrDefaultAsync(token);
                return detached is not null;
            });
            var detachedPublisher = new Contract.ActorRef(detached!);
            Check((await ViewAsync(scope, detachedPublisher))?.Header.Parent is null,
                "the detached creator has the exact retained issuing sender and no parent attachment");
            await CheckParkAndRollbackAsync(detachedPublisher);
            foreach (var waiter in overflowWaits.Append(rolledBack))
                if ((await ViewAsync(scope, waiter))?.Header.Status != Contract.ActorStatus.Running)
                    throw new InvalidOperationException("The refused publisher woke a member of the rolled-back cohort.");
            Check(true, "every waiter from the refused turn remains available to a fresh publication");
            await stop.CancelAsync();
            return 0;

            async Task<Contract.ActorRef> StartAsync(Contract.BoundScope tenant, string workflow, string operation)
            {
                var result = await ingress.SendAsync(tenant, new Contract.Target.Start(Spec(workflow)), operation, Contract.Kinds.Start,
                    cancellationToken: token);
                return result is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: { } reference } ? reference :
                    throw new InvalidOperationException($"Start {workflow} was refused: {result}");
            }

            async ValueTask<Contract.ActorView?> ViewAsync(Contract.BoundScope tenant, Contract.ActorRef reference) =>
                await reads.GetAsync(tenant, reference, token);

            async Task CheckOutputAsync(Contract.ActorRef actor, string value)
            {
                Contract.ActorView? view = null;
                await UntilAsync(async () => (view = await ViewAsync(scope, actor))?.Header.Status == Contract.ActorStatus.Finished);
                var output = await ((Contract.IActorTerminalOutputReads)reads)
                    .ReadTerminalOutputAsync(scope, actor, view!.Header.EndedAt!.Value, includeValues: true, token);
                Check(output?.Values is { } values && JsonNode.Parse(values)?["seen"]?.GetValue<string>() == value,
                    "the first exact received event carries the authored payload to the committed output");
            }

            async Task CheckParkAndRollbackAsync(Contract.ActorRef publisher)
            {
                await UntilAsync(async () => (await ViewAsync(scope, publisher))?.Park is not null);
                await using var db = open();
                var overflow = await db.Database.SqlQuery<int>($"""
                    SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_event_publication"
                    WHERE "Tenant" = {scope.Tenant} AND "Key" IN ({"authored-events_event:overflow"}, {"authored-events_event:rollback"})
                    """).SingleAsync(token);
                var fault = (await ViewAsync(scope, publisher))?.Header.Fault;
                Check(fault?.Contains("must be representable in its text encoding and fit", StringComparison.Ordinal) == true && overflow == 0 &&
                      !await db.Messages.AnyAsync(m => m.InboxScope == RootPublicEventTicket.Scope && !m.Done, token) &&
                      !await db.Messages.AnyAsync(m => m.Kind == Contract.Kinds.Event &&
                          m.Start != null && m.Start.Contains("authored-events_event:rollback"), token),
                    "an oversized event Parks the publisher and rolls back an earlier publication in the same turn");
            }

            async Task<int> WaitCountAsync(Contract.BoundScope tenant, string key)
            {
                await using var db = open();
                return await db.Subscriptions.CountAsync(s => s.Key == tenant.Tenant + "_event:" + key, token);
            }

            async Task UntilAsync(Func<Task<bool>> done)
            {
                while (!await done()) await Task.Delay(20, token);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static Workflow NativeWaiter(string id, string name) => Wf.Workflow(id, TestWf.Sequence("root",
        TestWf.Event("wait", name), Wf.SetOutput("seen", "seen", Binding.Result("wait", "Payload"))));

    private static Workflow Producer(string id, string key, params string[] payloads) => Wf.Workflow(id,
        TestWf.Sequence("root", payloads.Select((value, index) => TestWf.Publish("publish-" + index, key, value)).ToArray()));

    private static Contract.StartSpec Spec(string workflow) => PublicWorkflow.Start(NativeExecutionModel.Start(workflow));

    private static async Task<(Func<KernelDb> Open, Contract.IIngress Ingress, Contract.IActorReads Reads,
        IAsyncDisposable Owner, EventStartPort? Events, Func<CancellationToken, Task<IAsyncDisposable>> Restart)>
        OpenAsync(Contract.IActorType model, string provider, string path, bool inBatch, CancellationToken token, bool eventStarts = false,
            Func<Contract.BoundScope, Contract.ActorRef, string, bool>? authorizeOperator = null, bool protectsStarts = false,
            Func<IReplyTransport, IReplyTransport>? observeReplies = null, string node = "authored-event-owner",
            bool attachExisting = false, TimeSpan? deduplicationWindow = null)
    {
        if (eventStarts) authorizeOperator ??= Authorize;
        var loop = new LoopOptions
        {
            BalanceEvery = TimeSpan.FromMilliseconds(100), PollInterval = TimeSpan.FromMilliseconds(25),
            Window = TimeSpan.FromMilliseconds(400)
        };
        static void EndProcess(string reason) => throw new InvalidOperationException(reason);

        if (provider == "sqlite")
        {
            var sqlite = protectsStarts ? SqliteEmbeddedFoundation.WithRootStartProtection(path, node, model.Type, Protect, RootAdmissionPressure.DefaultTenantRequestsPerSecond)
                : new SqliteEmbeddedFoundation(path, node, model.Type);
            await sqlite.InstallAsync(token);
            var options = new DbContextOptionsBuilder<KernelDb>().UseSqlite(new SqliteConnectionStringBuilder
                { DataSource = path, Pooling = false }.ConnectionString).Options;
            KernelDb Open() => KernelDb.ForRoots(options);
            var bounded = authorizeOperator is not null && deduplicationWindow is { } window
                ? SqliteEmbeddedHosting.CreateRequests(path, node, model.Type, window, protectRootStart: protectsStarts ? Protect : null)
                : null;
            var owner = await StartAsync(token);
            var ingress = authorizeOperator is null ? await sqlite.OpenIngressAsync(token) :
                bounded is null ? await sqlite.OpenIngressWithOperatorsAsync(authorizeOperator, token)
                : await SqliteEmbeddedHosting.OpenFoundationWithOperatorsAsync(path, model.Type, authorizeOperator, bounded, token);
            var events = eventStarts ? new EventStartPort(sqlite.EventStarts.ApplyEventStartsAsync, sqlite.EventStarts.ListEventStartsAsync,
                sqlite.EventStarts.AdmitEventStartAsync, sqlite.EventStarts.ConfirmEventStartRegistrationDrainedAsync,
                sqlite.ConfirmPreparedStartAsync, sqlite.EventStarts.PruneSettledEventStartsAsync,
                sqlite.EventStarts.ReadEventStartTailAsync, sqlite.EventStarts.ReadEventStartPageAsync) : null;
            return (Open, ingress, sqlite.CreateReads(), owner, events, StartAsync);

            async Task<IAsyncDisposable> StartAsync(CancellationToken cancellationToken)
            {
                var host = bounded is null ? sqlite.CreateHostedService(model, EndProcess, loop, inBatch)
                    : SqliteNode.Over(path, node, model, EndProcess, loop, inBatch, requests: bounded);
                await host.StartAsync(cancellationToken);
                return host;
            }
        }

        var pg = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ??
            throw new InvalidOperationException("Use an empty dedicated PostgreSQL database.")).Options;
        KernelDb OpenPostgres() => PostgresPreviewHosting.CreateShippedContext(pg, model.Type);
        if (!attachExisting)
        {
            await using var database = OpenPostgres();
            Check(await PostgresFixtureDatabase.IsEmptyAsync(database, token), "the PostgreSQL fixture uses a dedicated empty database");
            await ProductStore.PrepareAsync(OpenPostgres, token);
        }
        var requests = protectsStarts
            ? PostgresPreviewHosting.CreateRequests(OpenPostgres, node, model.Type, deduplicationWindow, protectRootStart: Protect)
            : PostgresPreviewHosting.CreateRequests(OpenPostgres, node, model.Type);
        var foundation = authorizeOperator is null
            ? await PostgresPreviewHosting.OpenFoundationAsync(OpenPostgres, model.Type, requests, cancellationToken: token)
            : await PostgresPreviewHosting.OpenFoundationWithOperatorsAsync(OpenPostgres, model.Type, authorizeOperator, requests, cancellationToken: token);
        var hosted = await StartPostgresAsync(token);
        var admission = new RootAdmission(OpenPostgres, TimeSpan.FromHours(1));
        var port = eventStarts ? new EventStartPort(
            (scope, slot, revision, registrations, ct) => admission.ApplyEventStartsAsync(scope.Tenant, slot, revision, registrations, ct),
            (scope, after, ct) => admission.ListEventStartsAsync(scope.Tenant, after, ct),
            (scope, target, compose, protect, ct) => admission.AdmitEventStartAsync(scope.Tenant, target, compose, protect, ct),
            (scope, slot, revision, ct) => admission.ConfirmEventStartRegistrationDrainedAsync(scope.Tenant, slot, revision, ct),
            (scope, actor, issuance, ct) => PostgresPreviewHosting.ConfirmPreparedStartAsync(OpenPostgres, scope, actor, issuance, ct),
            (scope, ct) => admission.PruneSettledEventStartsAsync(scope.Tenant, ct),
            (scope, ct) => admission.ReadEventStartTailAsync(scope.Tenant, ct),
            (scope, after, through, limit, ct) => admission.ReadEventStartPageAsync(scope.Tenant, after, through, limit, ct)) : null;
        return (OpenPostgres, foundation, foundation, hosted, port, StartPostgresAsync);

        async Task<IAsyncDisposable> StartPostgresAsync(CancellationToken cancellationToken)
        {
            if (observeReplies is null)
                return await PostgresPreviewHosting.StartAsync(OpenPostgres, node, model, EndProcess, loop, cancellationToken,
                    Console.Error.WriteLine, (IReplyTransport)requests, fenceInBatch: inBatch);
            var service = new PostgresPreviewHostedService(OpenPostgres, node, model, EndProcess, loop, requests: requests)
                { ObserveReplies = observeReplies };
            await service.StartAsync(cancellationToken);
            return service;
        }

        static ValueTask<bool> Protect(PendingRootStart _, CancellationToken __) => ValueTask.FromResult(true);

        static bool Authorize(Contract.BoundScope scope, Contract.ActorRef _, string kind) =>
            scope.Tenant.StartsWith("authored-events", StringComparison.Ordinal) && kind == Contract.Kinds.Delete;
    }

    /// <summary>The owner matches a publication in pages after its author commits. Waits until no publication is pending.</summary>
    private static async Task MatchedAsync(Func<KernelDb> open, CancellationToken token)
    {
        while (true)
        {
            await using (var db = open())
                if (!await db.Messages.AnyAsync(message => message.InboxScope == RootPublicEventTicket.Scope && !message.Done, token)) return;
            await Task.Delay(20, token);
        }
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }
}
