using Elsa.Actors.Hosting;
using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class AuthoredStandaloneEventOutboxChecks
{
    private const string Node = "authored-standalone-event-owner";
    private const string Key = "event:standalone-bridge";
    private const string First = """{"order":42}""";
    private static readonly string Second = "[\"raw\",\"x\"]" + '\0';
    private static readonly ActorCore.BoundScope Scope = EmbeddedTenant.Bind("published");
    private static readonly ActorCore.BoundScope Foreign = ContractScopes.Bind("foreign");
    private static readonly ActorCore.BoundScope Isolated = EmbeddedActorTenant.Isolate(Scope, "test-run");

    internal static async Task<int> RunAsync(bool server, bool relayEnabled)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var token = deadline.Token;
        var actor = new Publisher();
        var loop = new LoopOptions { PollInterval = TimeSpan.FromMilliseconds(20) };
        var publisher = relayEnabled ? Scope : null;
        if (server)
        {
            var connection = ServerDatabase.Connection;
            var options = new DbContextOptionsBuilder<EngineDb>().UseServer(connection).Options;
            EngineDb OpenFor(ActorCore.BoundScope? scope) =>
                ServerHosting.CreateContext(options, actor.Type, scope);
            EngineDb Open() => OpenFor(publisher);
            Task Install(ActorCore.BoundScope? scope) => ProductStore.PrepareAsync(() => OpenFor(scope), token);
            await using (var db = Open())
                Require(await ServerDatabase.IsEmptyAsync(db, token), "the dedicated database is empty");
            await Install(publisher);

            var requests = ServerHosting.CreateRequests(Open, Node, actor.Type, protectRootStart: Allow);
            var foundation = await ServerHosting.OpenFoundationAsync(Open, actor.Type, requests, cancellationToken: token);
            var hosted = new ServerHostedService(Open, Node, actor, Refused, loop, requests: requests)
            {
                StartNode = (fault, ct) => ServerHosting.StartAsync(Open, Node, actor, Refused, loop, ct,
                    fault, requests, new Elsa.Workflows.Engine.Model.WorkflowActors.ScheduleActor())
            };
            IAuthoredStandaloneEventOutbox Bind(ActorCore.BoundScope scope) => ServerHosting.BindAuthoredStandaloneEvents(Open, scope);
            await using (hosted)
                await CheckAsync(hosted, foundation, foundation, Bind, token, relayEnabled);
            var wrong = relayEnabled ? null : Scope;
            await RequireRefusalAsync(() => ServerHosting.OpenFoundationAsync(() => OpenFor(wrong), actor.Type,
                cancellationToken: token), "the ingress refuses another relay mode");
            await using var installed = Open();
            await CheckOptionalAuthorityAsync(installed, publisher, Install, Bind, token);
        }
        else
        {
            var folder = Directory.CreateTempSubdirectory("authored-standalone-event");
            try
            {
                var path = Path.Combine(folder.FullName, "foundation.db");
                SqliteEmbeddedFoundation OpenFor(string node, ActorCore.BoundScope? scope) =>
                    SqliteEmbeddedFoundation.WithRootStartProtection(path, node, actor.Type, Allow, RootAdmissionPressure.DefaultTenantRequestsPerSecond, scope);
                var foundation = OpenFor(Node, publisher);
                await foundation.InstallAsync(token);
                var hosted = foundation.CreateHostedService(actor, Refused, loop,
                    auxiliaryActor: new Elsa.Workflows.Engine.Model.WorkflowActors.ScheduleActor());
                await using (hosted)
                    await CheckAsync(hosted, await foundation.OpenIngressAsync(token), foundation.CreateReads(),
                        foundation.BindAuthoredStandaloneEvents, token, relayEnabled);
                var options = new DbContextOptionsBuilder<EngineDb>().UseSqlite($"Data Source={path};Pooling=False").Options;
                await using var db = new EngineDb(options);
                await CheckOptionalAuthorityAsync(db, publisher, scope => OpenFor("cold-reader", scope).InstallAsync(token),
                    foundation.BindAuthoredStandaloneEvents, token);
            }
            finally { folder.Delete(recursive: true); }
        }
        return 0;
    }

    private static async Task CheckAsync(IHostedService owner, ActorCore.IIngress ingress, Contract.IActorReads reads,
        Func<ActorCore.BoundScope, IAuthoredStandaloneEventOutbox> bind, CancellationToken token, bool relayEnabled)
    {
        var outbox = bind(Scope);
        if (!relayEnabled)
        {
            await RequireRefusalAsync(() => outbox.ReadAsync(cancellationToken: token).AsTask(),
                "a disabled installation refuses the relay read");
            await RequireRefusalAsync(() => outbox.AcknowledgeAsync(new string('A', 64), new string('B', 64), token).AsTask(),
                "a disabled installation refuses the relay acknowledgement");
            await owner.StartAsync(token);
            try
            {
                var waiter = await StartAsync(Scope, "waiter");
                await WaitForAsync(Scope, waiter, ActorCore.ActorStatus.Running);
                var ordinary = await StartAsync(Scope, "single-author");
                await WaitForAsync(Scope, ordinary, ActorCore.ActorStatus.Finished);
                await WaitForAsync(Scope, waiter, ActorCore.ActorStatus.Finished);
                Require((await reads.GetAsync(Scope, waiter, token))!.Header.TypeData == First,
                    "the normal authored Event still reaches its live subscriber with the relay disabled");
            }
            finally { await StopAsync(); }
            return;
        }

        var author = await StartAsync(Scope, "author");
        var foreign = await StartAsync(Foreign, "foreign-author", "author");
        var isolated = await StartAsync(Isolated, "test-author", "author");
        var local = await StartAsync(Scope, "local");
        var rollback = await StartAsync(Scope, "rollback");
        var outside = await ingress.SendAsync(Scope, new ActorCore.Target.Event(Key), "outside", "event", First, cancellationToken: token);
        Require(outside.Outcome == ActorCore.AdmissionOutcome.Accepted, "outside publication is accepted through its own ingress route");
        Require((await outbox.ReadAsync(cancellationToken: token)).Count == 0,
            "admitted creators and outside Event ingress do not produce authored transfers");

        await owner.StartAsync(token);
        IReadOnlyList<AuthoredStandaloneEvent> captured;
        try
        {
            await WaitForAsync(Scope, author, ActorCore.ActorStatus.Finished);
            await WaitForAsync(Scope, local, ActorCore.ActorStatus.Finished);
            await WaitForAsync(Scope, rollback, ActorCore.ActorStatus.Faulted);
            await WaitForAsync(Foreign, foreign, ActorCore.ActorStatus.Finished);
            await WaitForAsync(Isolated, isolated, ActorCore.ActorStatus.Finished);
            captured = await outbox.ReadAsync(cancellationToken: token);
            Require(captured.Count == 2 && captured.All(eventItem => eventItem.Publisher == author &&
                    eventItem.EventName == Key && eventItem.CommittedAt > 0) &&
                captured.Select(row => row.Occurrence).Distinct().Count() == 2 &&
                captured.Select(row => row.Payload).ToHashSet().SetEquals([First, Second]),
                "only the successful bound author's committed publications appear, with exact distinct identity and wire");
            Require((await outbox.ReadAsync(captured[0].Cursor, token)).SequenceEqual(captured.Skip(1)),
                "a bounded continuation advances without claiming or deleting the first item");
            await RequireRefusalAsync(() => bind(Foreign).ReadAsync(cancellationToken: token).AsTask(),
                "another tenant cannot read the publisher's transfer rows");
            await RequireRefusalAsync(() => bind(Isolated).AcknowledgeAsync(captured[0].Occurrence, captured[0].TransferFingerprint, token).AsTask(),
                "an isolated TestRun host cannot acknowledge any ordinary transfer");
        }
        finally { await StopAsync(); }

        var cold = bind(Scope);
        Require((await cold.ReadAsync(cancellationToken: token)).SequenceEqual(captured),
            "a cold observer receives the same stable rows until destination acknowledgement");
        var first = captured[0];
        Require(!await cold.AcknowledgeAsync(first.Occurrence, new string('A', 64), token) &&
            (await cold.ReadAsync(cancellationToken: token)).SequenceEqual(captured),
            "a wrong fingerprint cannot acknowledge an existing publication");
        Require(await cold.AcknowledgeAsync(first.Occurrence, first.TransferFingerprint, token) &&
            !await cold.AcknowledgeAsync(first.Occurrence, first.TransferFingerprint, token) &&
            (await cold.ReadAsync(cancellationToken: token)).SequenceEqual(captured.Skip(1)),
            "exact acknowledgement settles independently, and duplicate acknowledgement has no effect");
        var second = captured[1];
        Require(await cold.AcknowledgeAsync(second.Occurrence, second.TransferFingerprint, token) &&
            (await cold.ReadAsync(cancellationToken: token)).Count == 0, "all destination acknowledgements clear the pending set");

        async Task StopAsync()
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await owner.StopAsync(stop.Token);
        }

        async Task<ActorCore.ActorRef> StartAsync(ActorCore.BoundScope scope, string operation, string? mode = null)
        {
            var result = await ingress.SendAsync(scope, new ActorCore.Target.Start(new(Publisher.ActorType, mode ?? operation, "{}")),
                operation, ActorCore.Kinds.Start, cancellationToken: token);
            return result is { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: { } started }
                ? started : throw new InvalidOperationException($"The fixture start {operation} was refused as {result}.");
        }

        async Task WaitForAsync(ActorCore.BoundScope scope, ActorCore.ActorRef reference, ActorCore.ActorStatus status)
        {
            while ((await reads.GetAsync(scope, reference, token))?.Header.Status != status)
                await Task.Delay(20, token);
        }
    }

    private static async Task CheckOptionalAuthorityAsync(EngineDb db, ActorCore.BoundScope? publisher,
        Func<ActorCore.BoundScope?, Task> install, Func<ActorCore.BoundScope, IAuthoredStandaloneEventOutbox> bind, CancellationToken token)
    {
        await install(publisher);
        var tenant = publisher?.Tenant;
        Require(await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM "elsa_engine_authored_event_host"
                    WHERE "Singleton" = true AND "Tenant" IS NOT DISTINCT FROM {tenant})
                    AND NOT EXISTS (SELECT 1 FROM "elsa_engine_authored_event_transfer") AS "Value"
                """).SingleAsync(token),
            "the singleton records the configured relay mode and the transfer table has no pending rows");
        await RequireRefusalAsync(() => install(publisher is null ? Scope : null), "an installed store refuses the other relay mode");
        if (publisher is not null)
            await RequireRefusalAsync(() => install(Foreign), "an installed relay refuses another publisher scope");

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_authored_event_host" SET "Tenant" = {Foreign.Tenant} WHERE "Singleton" = true
            """, token);
        await RequireRefusalAsync(() => bind(Scope).ReadAsync(cancellationToken: token).AsTask(),
            "the relay transaction rejects drift in the physical publisher scope");
        await RequireRefusalAsync(() => install(publisher), "installation rejects drift in the physical publisher scope");

        await db.Database.ExecuteSqlRawAsync("""DELETE FROM "elsa_engine_authored_event_host" """, token);
        await RequireRefusalAsync(() => install(publisher), "installation refuses a missing relay singleton");
        Require(!await db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS (SELECT 1 FROM "elsa_engine_authored_event_host") AS "Value"
                """).SingleAsync(token), "the installer did not recreate the missing singleton");
    }

    private static async Task RequireRefusalAsync(Func<Task> work, string description)
    {
        try { await work(); }
        catch (Exception error) when (error is StoreFormatException or NotSupportedException)
        {
            Console.WriteLine("ok " + description);
            return;
        }
        throw new InvalidOperationException(description);
    }

    private static ValueTask<bool> Allow(PendingRootStart start, CancellationToken token) => ValueTask.FromResult(true);

    private static void Refused(string reason) => throw new InvalidOperationException(reason);

    private static void Require(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }

    private sealed class Publisher : ActorCore.IActorType
    {
        internal const string ActorType = "standalone-event-publisher";
        public string Type => ActorType;
        public bool Withholds(ActorCore.ActorHeader header) => false;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);
        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken token) => throw new NotSupportedException();

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken)
        {
            turn.State = "{}";
            if (turn.Header.TypeData == "waiter")
            {
                if (turn.Inbox.Single().Event is null)
                    turn.Subscribe(Key, "live");
                else
                {
                    turn.SetHeader(turn.Inbox.Single().Payload!, turn.Header.Labels);
                    turn.End(ActorCore.ActorStatus.Finished);
                }
                return ValueTask.CompletedTask;
            }
            if (turn.Header.TypeData == "local")
                turn.Emit(Key, First);
            else
            {
                turn.Publish(Key, First, TimeSpan.Zero);
                if (turn.Header.TypeData == "rollback") throw new InvalidOperationException("rollback authored Event");
                if (turn.Header.TypeData != "single-author") turn.Publish(Key, Second, TimeSpan.Zero);
            }
            turn.End(ActorCore.ActorStatus.Finished);
            return ValueTask.CompletedTask;
        }
    }
}
