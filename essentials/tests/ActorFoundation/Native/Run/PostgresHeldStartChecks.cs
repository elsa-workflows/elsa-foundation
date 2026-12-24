using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Elsa.ActorFoundation.TestSupport;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Postgres;
using Kernel.Runtime.Hosting;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

// K10 7b-2 (#4229): a held root start on a store with held replies. One node runs through PostgresPreviewHostedService with
// the Foundation's requests as its reply transport, and an edge in the Sim's shape matches a request's route
// (HttpRouteMatcher) and starts the route's workflow with the request as its trigger, holding the caller for the response.
// The protected variant also verifies the prepared-start protocol before admitting the same authored workflows.
internal static class PostgresHeldStartChecks
{
    private const string Node = "held-start-node";
    private const long RequestTimeout = 10_000;

    internal static async Task<int> RunAsync(bool protectedStarts)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var stop = deadline.Token;
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Supply a fresh PostgreSQL preview database.");
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
        KernelDb Open() => ProductStore.OpenPostgres(options, protectedStarts);
        await using (var db = Open())
            Require(await PostgresFixtureDatabase.IsEmptyAsync(db, stop), "the held-start check uses an empty PostgreSQL database");
        var store = new EfStore(Open, postgres: true);
        await ProductStore.PrepareAsync(Open, stop);

        var registry = new WorkflowRegistry()
            .Add(Wf.Workflow("orders", TestWf.Sequence("main",
                PrototypeHttp.HttpEndpoint("start", "orders"),
                PrototypeHttp.Respond("created", Binding.Result("start", "Body.name"), 201))))
            .Add(Wf.Workflow("slow", TestWf.Sequence("main",
                PrototypeHttp.HttpEndpoint("start", "slow"),
                Wf.Node<PostgresHeldDirectChecks.ApprovalSignal>("approve"),
                PrototypeHttp.Respond("approved", "approved"))))
            .Add(Wf.Workflow("early", TestWf.Sequence("main",
                PrototypeHttp.HttpEndpoint("start", "early", respondBeforeCommit: true),
                PrototypeHttp.Respond("early-response", "early", 202))));
        var routes = new HttpRoutes(registry);
        var actor = new WorkflowActor.WorkflowActor([new NativeExecutionModel(registry)]);

        // Refused before anything runs: a store with held replies needs the transport its callers wait on.
        await RequireRefusedAsync(() => PostgresPreviewHosting.StartAsync(Open, Node, actor, _ => { }, cancellationToken: stop),
            "a node on a store with held replies needs the reply transport its callers wait on");

        var offers = new ConcurrentQueue<PendingRootStart>();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unblock = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var behavior = 0;
        var scope = EmbeddedTenant.Bind("held-start");
        var edge = protectedStarts
            ? PostgresPreviewHosting.CreateRequestsWithRootStartProtection(Open, Node, actor.Type, ProtectAsync)
            : PostgresPreviewHosting.CreateRequests(Open, Node, actor.Type);
        var foundation = await PostgresPreviewHosting.OpenFoundationAsync(Open, actor.Type, edge, cancellationToken: stop);
        var requests = foundation.Requests ?? throw new InvalidOperationException("A reply node opens held requests.");
        var clock = new PostgresRootAdmission(Open, TimeSpan.FromHours(1));
        var witness = protectedStarts ? null : new CommitWitness(Open, requests);
        var escalated = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await RequireArgumentRefusedAsync(() => PostgresPreviewHosting.StartAsync(Open, "another-node", actor, _ => { },
                cancellationToken: stop, requests: requests),
            "a node is refused the held callers of another node");
        var loop = new LoopOptions { PollInterval = TimeSpan.FromMilliseconds(20) };
        await using var service = protectedStarts
            ? PostgresPreviewHostedService.CreateWithAuxiliaryActor(Open, Node, actor, new Kernel.WorkflowActor.ScheduleActor(),
                message => escalated.TrySetResult(message), loop, requests: requests)
            : new PostgresPreviewHostedService(Open, Node, actor, message => escalated.TrySetResult(message), loop, requests: requests)
                { ObserveReplies = _ => witness! };
        PendingRootStart? oneWayOffer = null;
        if (protectedStarts)
        {
            var starts = edge.BindProtectedRootStarts(scope);
            const string operation = "protected-one-way";
            var spec = Start(routes, "POST", "/orders", new JsonObject { ["name"] = "Durable" });
            var ordinary = await foundation.SendAsync(scope, new Contract.Target.Start(spec), operation,
                Contract.Kinds.Start, cancellationToken: stop);
            var admitted = await starts.StartAsync(operation, spec, stop);
            oneWayOffer = offers.Single();
            var creator = await clock.ReadPendingCreatorAsync(scope.Tenant, oneWayOffer.Actor.Id, stop);
            Require(ordinary.Outcome == Contract.AdmissionOutcome.Accepted && ordinary.Actor != oneWayOffer.Actor &&
                    admitted is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: { } oneWayActor } && oneWayActor == oneWayOffer.Actor &&
                    creator is { ReplyTo: null } && await PreparedCountAsync() == 0 &&
                    await PostgresPreviewHosting.Proofs(Open, scope).HasStartedAsync(oneWayOffer.Actor, oneWayOffer.Issuance, stop),
                "one-way start returns the protected durable birth before an owner runs and after consuming its preparation");
            await using (var proof = Open())
            {
                var wrongDigest = await PreparedBirthProofWitness.DifferentDigestAsync(proof, scope, oneWayOffer, stop);
                Require(!await PostgresPreviewHosting.Proofs(Open, scope).HasStartedAsync(oneWayOffer.Actor, wrongDigest, stop) &&
                        !await PostgresPreviewHosting.Proofs(Open, ContractScopes.Bind("other")).HasStartedAsync(oneWayOffer.Actor, oneWayOffer.Issuance, stop) &&
                        !await PostgresPreviewHosting.Proofs(Open, scope).HasStartedAsync(ordinary.Actor!.Value, oneWayOffer.Issuance, stop),
                    "positive birth proof requires the signed fingerprint, actor and tenant of the accepted birth");
            }
            Require(await starts.StartAsync(operation, spec, stop) is { Outcome: Contract.AdmissionOutcome.Duplicate, Actor: { } replay } &&
                    replay == oneWayOffer.Actor && offers.Count == 1, "one-way duplicate returns its exact durable receipt without repinning");
            Require(await starts.StartAsync(operation, spec with { TypeData = spec.TypeData + "-changed" }, stop) is
                    { Outcome: Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.Conflict, Actor: null } && offers.Count == 1,
                "a one-way repeat that would start something else is a conflict, never the first birth");
            behavior = 1;
            Require(await starts.StartAsync("one-way-denied", spec, stop) is
                    { Outcome: Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.TargetMismatch, Actor: null } &&
                    await PostgresPreviewHosting.ConfirmPreparedStartAsync(Open, scope, offers.Last().Actor,
                        offers.Last().Issuance, stop) == RootStartProof.PreparationDisarmed &&
                    !await PostgresPreviewHosting.Proofs(Open, scope).HasStartedAsync(offers.Last().Actor, offers.Last().Issuance, stop),
                "one-way refusal disarms its exact preparation without admitting an actor");
            behavior = 0;
            await using (var blocker = Open())
            await using (var transaction = await blocker.Database.BeginTransactionAsync(stop))
            {
                await blocker.Database.ExecuteSqlRawAsync("""LOCK TABLE ONLY "FoundationPreparedRootStarts" IN ACCESS EXCLUSIVE MODE""", stop);
                Require(await starts.StartAsync("one-way-contended", spec, stop).AsTask()
                        .WaitAsync(ProtectedStartRules.OneWayBudget + TimeSpan.FromSeconds(4), stop) is
                        { Outcome: Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.NodeBusy, RetryAfter: { }, Actor: null } &&
                        offers.Count == 2,
                    "the one-way budget cancels a contended PostgreSQL preparation lock before any protection call");
            }
            await CheckOwnerWakesAsync(Open, actor.Type, edge, starts, scope, spec, stop);
            offers.Clear();
        }
        await service.StartAsync(stop);
        try
        {
            // 1. An HTTP-style start, answered with its response.
            var created = await SendAsync(foundation, clock, routes, scope, "POST", "/Orders", new JsonObject { ["name"] = "Ada" }, "order-1", RequestTimeout, stop);
            Require(created.Reply is { Error: null, Channel: "response", Item: JsonNode } &&
                Values.To<HttpResponse>((JsonNode)created.Reply.Item!) is { StatusCode: 201 } response &&
                response.Body?.GetValue<string>() == "Ada",
                "an HTTP start admitted with a held reply is answered with its workflow's response");
            if (witness is not null)
                Require(witness.Sends.TryGetValue("Ada", out var finishedAtFirst) && finishedAtFirst == 1,
                    "the start's response is released after the commit of the turn that wrote it");
            var order = await ReadRootAsync(store, scope, created.Actor!.Value, stop);
            Require(order is { Status: InstanceStatus.Finished } && created.Reply.Actor == created.Actor,
                "the reply names the exact committed Finished root");
            if (protectedStarts)
                Require(offers.Count == 1 && offers.First().Actor == created.Actor &&
                    await PreparedCountAsync() == 0,
                    "the committed root consumed its exact prepared row");

            // 2. A repeat of the operation starts nothing and is not answered with the first start's response.
            var births = await BirthsAsync(Open, stop);
            var repeat = await SendAsync(foundation, clock, routes, scope, "POST", "/orders", new JsonObject { ["name"] = "Grace" }, "order-1", 1_500, stop);
            Require(repeat.Reply is { Error: "timeout", Status: Contract.ActorStatus.Finished, Channel: null } && await BirthsAsync(Open, stop) == births,
                "a repeated held start reaches the root its operation started, starts no other, and ends at its deadline with that root's status");
            if (protectedStarts) Require(offers.Count == 1, "a live duplicate never asks the host to pin again");

            // 3. Past its deadline the caller is answered with a timeout while the workflow keeps running.
            var slow = await SendAsync(foundation, clock, routes, scope, "POST", "/slow", new JsonObject(), "slow-1", 1_500, stop);
            Require(slow.Reply is { Error: "timeout", Status: Contract.ActorStatus.Running },
                "a held start whose workflow does not answer by the deadline ends with a timeout (504) while its root runs");
            // The root goes on: a held direct request to it is answered when it ends.
            var waiting = await store.ReadFirstRootAsync(scope.Tenant, slow.Actor!.Value.Id, stop);
            var frame = Json.Read<NativeState>(waiting!.State!).Frames.Values.Single(f => f.Node == "approve").Id;
            var approved = await foundation.RequestAsync(scope, new Contract.Target.Ref(slow.Actor.Value), "approve-1", CompositeSignal.Kind,
                Json.Write(new CompositeSignal(frame, "approve", "Ada")), null, new(null, await clock.ReadReplyTimeAsync(stop) + RequestTimeout), stop);
            Require(approved is { Error: null, Channel: "response", Item: JsonNode } &&
                Values.To<HttpResponse>((JsonNode)approved.Item!) is { StatusCode: 200 },
                "the timed-out start's root runs on, and a held direct request to it is answered with its response");
            var expired = await foundation.RequestAsync(scope, new Contract.Target.Start(Start(routes, "POST", "/slow", new JsonObject())),
                "slow-expired", Contract.Kinds.Start, null, null, new(null, 1), stop);
            Require(expired is { Error: "timeout", Status: null } && await BirthsAsync(Open, stop) == births + 1,
                "a held start whose deadline has already passed admits nothing");

            // A start this edge does not run is answered "missing", and admits nothing.
            var foreignType = await foundation.RequestAsync(scope, new Contract.Target.Start(new("another-type", "data")), "foreign-1",
                Contract.Kinds.Start, null, null, new(null, await clock.ReadReplyTimeAsync(stop) + RequestTimeout), stop);
            var ephemeral = await foundation.RequestAsync(scope,
                new Contract.Target.Start(Start(routes, "POST", "/orders", new JsonObject()) with { Ephemeral = true }), "ephemeral-1",
                Contract.Kinds.Start, null, null, new(null, await clock.ReadReplyTimeAsync(stop) + RequestTimeout), stop);
            Require(foreignType is { Error: "missing" } && ephemeral is { Error: "missing" } && await BirthsAsync(Open, stop) == births + 1,
                "a held start of another actor type, or an ephemeral one, is answered missing and admits nothing");

            // 4. A route that responds before the commit releases its response when the turn ends, before its root commits.
            var finishedBefore = witness?.Finished(scope.Tenant);
            var early = await SendAsync(foundation, clock, routes, scope, "POST", "/early", new JsonObject(), "early-1", RequestTimeout, stop);
            Require(early.Reply is { Error: null, Channel: "response", Item: JsonNode } &&
                Values.To<HttpResponse>((JsonNode)early.Reply.Item!) is { StatusCode: 202 },
                "a start on a respond-before-commit route is answered with its response");
            if (witness is not null)
                Require(witness.Sends.TryGetValue("early", out var finishedAtEarly) && finishedAtEarly == finishedBefore,
                    "a respond-before-commit response is released before the turn's commit");
            Require(early.Reply.Actor is null, "an early reply supplies no link to an uncommitted run");
            Require(await ReadRootAsync(store, scope, early.Actor!.Value, stop) is { Status: InstanceStatus.Finished },
                "the respond-before-commit root still commits Finished");

            if (protectedStarts)
            {
                var committed = await BirthsAsync(Open, stop);
                behavior = 1;
                var refused = await RequestOnlyAsync("refused-held", 4_000);
                Require(refused.RefusalReason == Contract.RefusalReason.TargetMismatch && await BirthsAsync(Open, stop) == committed &&
                    await PreparedCountAsync() == 0, "definitive protection refusal consumes the preparation without creating a root");
                behavior = 2;
                var waitingProtection = RequestOnlyAsync("timed-held", 1_500);
                await blocked.Task.WaitAsync(stop);
                var timed = await waitingProtection;
                unblock.TrySetResult(true);
                Require(timed.Error == "timeout" && await BirthsAsync(Open, stop) == committed,
                    "the caller's budget expires during uncooperative host protection with no root admission");
                var expiredOffer = offers.Last();
                await PruneBesideAnotherRemovalAsync(Open, scope, expiredOffer.Actor.Id, stop);
                Require(await PostgresPreviewHosting.ConfirmPreparedStartAsync(Open, scope, expiredOffer.Actor,
                        expiredOffer.Issuance, stop) == RootStartProof.PreparationDisarmed &&
                        !await PostgresPreviewHosting.Proofs(Open, scope).HasStartedAsync(expiredOffer.Actor, expiredOffer.Issuance, stop),
                    "the pruned preparation cannot admit its exact held root");
                var finishedOffer = offers.First();
                Require(await PostgresPreviewHosting.ConfirmPreparedStartAsync(Open, scope, finishedOffer.Actor,
                        finishedOffer.Issuance, stop) == RootStartProof.Unresolved,
                    "the finished held root keeps its protection until retirement");
                var policies = (Contract.IActorRetentionPolicies)foundation;
                Require(await policies.TryApplyRetentionPolicyAsync(scope, 0, new(Finished: TimeSpan.Zero),
                        long.MaxValue, cancellationToken: stop) is { Outcome: Contract.ActorRetentionPolicyChangeOutcome.Applied },
                    "the host enables terminal retention");
                var terminal = await foundation.GetAsync(scope, finishedOffer.Actor, stop);
                Require(terminal?.Selection is not null &&
                        (await foundation.AdmitRetentionDeleteAsync(scope, finishedOffer.Actor, terminal.Selection, stop)).Outcome ==
                        Contract.AdmissionOutcome.Accepted, "normal retention accepts the exact held root");
                while (await PostgresPreviewHosting.ConfirmPreparedStartAsync(Open, scope, finishedOffer.Actor,
                           finishedOffer.Issuance, stop) != RootStartProof.BirthRetired)
                    await Task.Delay(25, stop);
                Console.WriteLine("ok protected held root retires with its committed deletion mark");
                Require(oneWayOffer is not null &&
                        await ReadRootAsync(store, scope, oneWayOffer.Actor, stop) is { Status: InstanceStatus.Finished } &&
                        await PostgresPreviewHosting.ConfirmPreparedStartAsync(Open, scope, oneWayOffer.Actor, oneWayOffer.Issuance, stop) ==
                            RootStartProof.Unresolved,
                    "the one-way birth finishes on the owner and remains protected until retirement");
                var oneWayTerminal = await foundation.GetAsync(scope, oneWayOffer!.Actor, stop);
                await using (var proof = Open())
                    await PreparedBirthProofWitness.ExpireReceiptAsync(proof, scope, oneWayOffer, stop);
                Require(await PostgresPreviewHosting.Proofs(Open, scope).HasStartedAsync(oneWayOffer.Actor, oneWayOffer.Issuance, stop),
                    "the exact birth still proves commitment after its ordinary operation receipt expires and is removed");
                Require(oneWayTerminal?.Selection is not null &&
                        (await foundation.AdmitRetentionDeleteAsync(scope, oneWayOffer.Actor, oneWayTerminal.Selection, stop)).Outcome ==
                            Contract.AdmissionOutcome.Accepted, "normal retention accepts the exact protected one-way root");
                while (await PostgresPreviewHosting.ConfirmPreparedStartAsync(Open, scope, oneWayOffer.Actor,
                           oneWayOffer.Issuance, stop) != RootStartProof.BirthRetired)
                    await Task.Delay(25, stop);
                Require(await PostgresPreviewHosting.Proofs(Open, scope).HasStartedAsync(oneWayOffer.Actor, oneWayOffer.Issuance, stop),
                    "the retained birth survives terminal actor retirement and receipt removal");
            }

            async Task<Contract.Reply> RequestOnlyAsync(string id, long timeout)
            {
                var now = await clock.ReadReplyTimeAsync(stop);
                return await foundation.RequestAsync(scope, new Contract.Target.Start(Start(routes, "POST", "/orders", new() { ["name"] = "Late" })),
                    id, Contract.Kinds.Start, null, null, new(null, now + timeout, false), stop);
            }

            Require(!escalated.Task.IsCompleted && service.LastError is null, "the node ran the held starts without a fault");
        }
        finally
        {
            unblock.TrySetResult(false);
            await service.StopAsync(CancellationToken.None);
        }
        if (oneWayOffer is not null)
            Require(await PostgresPreviewHosting.Proofs(Open, scope).HasStartedAsync(oneWayOffer.Actor, oneWayOffer.Issuance, stop),
                "a fresh PostgreSQL connection can prove the same retired birth after the owner stops");
        return 0;

        async Task<int> PreparedCountAsync()
        {
            await using var db = Open();
            return await db.Database.SqlQueryRaw<int>("""SELECT count(*)::integer AS "Value" FROM "FoundationPreparedRootStarts" """).SingleAsync(stop);
        }

        async ValueTask<bool> ProtectAsync(PendingRootStart offer, CancellationToken token)
        {
            offers.Enqueue(offer);
            await using var db = Open();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '1s'", token);
            Require(await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "FoundationPreparedRootStarts" SET "Deadline" = "Deadline"
                WHERE "Reference" = {offer.Actor.Id} AND "Tenant" = {offer.Tenant}
                """, token) == 1, "protection sees the committed exact preparation and can obtain its write lock");
            Require(!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM "FoundationRootBirths" WHERE "Reference" = {offer.Actor.Id}) AS "Value"
                """).SingleAsync(token), "protection runs before birth admission");
            await transaction.RollbackAsync(token);
            if (offers.Count == 1)
                Require(!await PostgresPreviewHosting.Proofs(Open, scope).HasStartedAsync(offer.Actor, offer.Issuance, token),
                    "a committed preparation alone provides no positive birth proof");
            if (behavior != 2) return behavior == 0;
            blocked.TrySetResult();
            return await unblock.Task;
        }
    }

    private static Contract.StartSpec Start(HttpRoutes routes, string method, string path, JsonObject body)
    {
        var match = HttpRouteMatcher.Match(routes, method, path);
        var route = match.Route is { Start: true } start ? start : throw new InvalidOperationException($"No start route for {method} {path}.");
        return WorkflowActor.WorkflowActor.Start(NativeExecutionModel.Start(route.Workflow, triggerNode: route.Node,
            trigger: Values.From(new HttpRequest(method, path, body) { RouteValues = match.Values })));
    }

    // The edge: the route's start, held until the response or the deadline; the root it started, read back by its operation.
    private static async Task<(Contract.Reply Reply, Contract.ActorRef? Actor)> SendAsync(PostgresPreviewFoundation foundation,
        PostgresRootAdmission clock, HttpRoutes routes, Contract.BoundScope scope, string method, string path, JsonObject body, string id,
        long timeout, CancellationToken stop)
    {
        var route = HttpRouteMatcher.Match(routes, method, path).Route!;
        // Reply deadlines are in database milliseconds.
        var now = await clock.ReadReplyTimeAsync(stop);
        var reply = await foundation.RequestAsync(scope, new Contract.Target.Start(Start(routes, method, path, body)), id,
            Contract.Kinds.Start, null, null, new(null, now + timeout, route.RespondBeforeCommit), stop);
        // A start's repeat returns its root: the plain send of the same operation names it.
        var admitted = await foundation.SendAsync(scope, new Contract.Target.Start(Start(routes, method, path, body)), id, Contract.Kinds.Start,
            cancellationToken: stop);
        Require(admitted.Outcome == Contract.AdmissionOutcome.Duplicate, $"the held start '{id}' was admitted once");
        return (reply, admitted.Actor);
    }

    private static async Task<EfStore.RootImage?> ReadRootAsync(EfStore store, Contract.BoundScope scope, Contract.ActorRef actor, CancellationToken stop)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (await store.ReadFirstRootAsync(scope.Tenant, actor.Id, stop) is { Status: not InstanceStatus.Running } done) return done;
            await Task.Delay(20, stop);
        }
        return await store.ReadFirstRootAsync(scope.Tenant, actor.Id, stop);
    }

    private static async Task<int> BirthsAsync(Func<KernelDb> open, CancellationToken stop)
    {
        await using var db = open();
        return await db.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM "FoundationRootBirths" """).SingleAsync(stop);
    }

    private static async Task RequireArgumentRefusedAsync(Func<Task> start, string description)
    {
        try { await start(); }
        catch (ArgumentException) { Console.WriteLine($"ok {description}"); return; }
        throw new InvalidOperationException(description);
    }

    // The owner sends a turn's response and then its end back to back: each caller must take the response, however the
    // deliveries interleave. Part one sends both straight to the edge for many callers at once; part two runs many held
    // starts at once through a node that answers through the same edge.
    internal static async Task<int> RunOrderAsync(int callers, int starts)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(300));
        var stop = deadline.Token;
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Supply a fresh PostgreSQL preview database.");
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
        KernelDb Open() => ProductStore.OpenPostgres(options);
        await using (var db = Open())
            Require(await PostgresFixtureDatabase.IsEmptyAsync(db, stop), "the reply-order check uses an empty PostgreSQL database");
        await ProductStore.PrepareAsync(Open, stop);
        var clock = new PostgresRootAdmission(Open, TimeSpan.FromHours(1));
        var foundation = await PostgresPreviewHosting.OpenFoundationAsync(Open, WorkflowActor.WorkflowActor.ActorType,
            PostgresPreviewHosting.CreateRequests(Open, Node, WorkflowActor.WorkflowActor.ActorType), cancellationToken: stop);
        var requests = foundation.Requests!;
        IReplyTransport transport = requests;

        var now = await clock.ReadReplyTimeAsync(stop);
        var lost = 0;
        await Task.WhenAll(Enumerable.Range(0, callers).Select(i => Task.Run(async () =>
        {
            var caller = requests.Pending.OpenBound("caller-" + i, now + 120_000, "order", null);
            transport.Send(Node, new Reply(caller.Registration, $"k{i}#0", Request.Response, "response") { Tenant = "order" });
            transport.Send(Node, new Reply(caller.Registration, $"k{i}#end", null, null, InstanceStatus.Finished) { Tenant = "order" });
            if ((await requests.Pending.CompletionOf(caller).WaitAsync(stop)).Channel != Request.Response) Interlocked.Increment(ref lost);
        }, stop)));
        Require(lost == 0, $"each of {callers} callers sent a response and an end back to back, at once, takes the response");

        // A time read that fails while a response waits: its end, sent after the failure, does not overtake it.
        var failures = 0;
        var failing = 0;
        var readTime = requests.ReplyClock;
        requests.ReplyClock = token =>
        {
            if (Volatile.Read(ref failing) > 0)
            {
                Interlocked.Decrement(ref failing);
                Interlocked.Increment(ref failures);
                throw new TimeoutException("injected: the reply clock read failed");
            }
            return readTime(token);
        };
        var overtaken = 0;
        for (var i = 0; i < 20; i++)
        {
            var caller = requests.Pending.OpenBound("failing-" + i, now + 120_000, "order", null);
            var before = Volatile.Read(ref failures);
            Volatile.Write(ref failing, 2);
            transport.Send(Node, new Reply(caller.Registration, $"f{i}#0", Request.Response, "response") { Tenant = "order" });
            while (Volatile.Read(ref failures) == before) await Task.Delay(1, stop);
            transport.Send(Node, new Reply(caller.Registration, $"f{i}#end", null, null, InstanceStatus.Finished) { Tenant = "order" });
            // A dropped reply leaves its caller waiting: fail by name instead of at the run's deadline.
            Reply answer;
            try { answer = await requests.Pending.CompletionOf(caller).WaitAsync(TimeSpan.FromSeconds(10), stop); }
            catch (TimeoutException) { throw new InvalidOperationException($"caller {i} was never answered after a failed time read: a reply was dropped"); }
            if (answer.Channel != Request.Response) overtaken++;
        }
        requests.ReplyClock = readTime;
        Require(overtaken == 0 && failures >= 20,
            $"after {failures} failed time reads, each response is still delivered before the end sent after the failure");

        var registry = new WorkflowRegistry().Add(Wf.Workflow("orders", TestWf.Sequence("main",
            PrototypeHttp.HttpEndpoint("start", "orders"), PrototypeHttp.Respond("created", Binding.Result("start", "Body.name"), 201))));
        var routes = new HttpRoutes(registry);
        await using var service = new PostgresPreviewHostedService(Open, Node, new WorkflowActor.WorkflowActor([new NativeExecutionModel(registry)]),
            message => throw new InvalidOperationException(message), new() { PollInterval = TimeSpan.FromMilliseconds(20) }, requests: requests);
        await service.StartAsync(stop);
        var scope = EmbeddedTenant.Bind("reply-order");
        int answered = 0, unanswered = 0;
        using var width = new SemaphoreSlim(16);
        try
        {
            await Task.WhenAll(Enumerable.Range(0, starts).Select(async i =>
            {
                await width.WaitAsync(stop);
                try
                {
                    var reply = await foundation.RequestAsync(scope, new Contract.Target.Start(Start(routes, "POST", "/orders", new JsonObject { ["name"] = "n" + i })),
                        "order-" + i, Contract.Kinds.Start, null, null, new(null, await clock.ReadReplyTimeAsync(stop) + 30_000), stop);
                    if (reply is { Error: null, Channel: "response", Item: JsonNode item } && Values.To<HttpResponse>(item)?.Body?.GetValue<string>() == "n" + i)
                        Interlocked.Increment(ref answered);
                    else Interlocked.Increment(ref unanswered);
                }
                finally { width.Release(); }
            }));
        }
        finally { await service.StopAsync(CancellationToken.None); }
        Require(answered == starts && unanswered == 0, $"each of {starts} held starts, 16 at a time, is answered with its own response");
        return 0;
    }

    // The owner would find each message at its next poll, so only this check notices a lost wake hint.
    private static async Task CheckOwnerWakesAsync(Func<KernelDb> open, string actorType, PostgresDirectRequests edge,
        IProtectedRootStarts starts, Contract.BoundScope scope, Contract.StartSpec spec, CancellationToken stop)
    {
        var foundation = await PostgresPreviewHosting.OpenFoundationWithOperatorsAsync(open, actorType, (_, _, _) => true, edge, cancellationToken: stop);
        var signal = new InProcessWakeSignal();
        List<int> woken = [];
        signal.Listen(target => woken.Add(target.Partition));
        var wake = edge.Wake ?? throw new InvalidOperationException("The held requests carry no wake hint.");
        wake.Attach(signal);
        try
        {
            var plain = await CheckAsync("a plain start",
                () => foundation.SendAsync(scope, new Contract.Target.Start(spec), "wake-plain", Contract.Kinds.Start, cancellationToken: stop));
            await CheckAsync("a protected start", () => starts.StartAsync("wake-protected", spec, stop));
            await CheckAsync("a message",
                () => foundation.SendAsync(scope, new Contract.Target.Ref(plain), "wake-message", "poke", cancellationToken: stop));
            await CheckAsync("an operator command",
                () => foundation.SendAsync(scope, new Contract.Target.Ref(plain), "wake-suspend", Contract.Kinds.Suspend, cancellationToken: stop));
        }
        finally
        {
            wake.Detach(signal);
        }

        async Task<Contract.ActorRef> CheckAsync(string name, Func<ValueTask<Contract.Admission>> admit)
        {
            woken.Clear();
            var accepted = await admit();
            Require(accepted is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, $"{name} is accepted before an owner runs");
            var actor = accepted.Actor!.Value;
            await using var db = open();
            var partition = await db.Database.SqlQuery<int>($"""
                SELECT "Partition" AS "Value" FROM "FoundationRootBirths" WHERE "Reference" = {actor.Id}
                """).SingleAsync(stop);
            Require(woken.SequenceEqual([partition]), $"{name} tells its partition's owner once");
            Require((await admit()).Outcome == Contract.AdmissionOutcome.Duplicate && woken.Count == 1, $"a repeat of {name} wakes no owner");
            return actor;
        }
    }

    private static async Task RequireRefusedAsync(Func<Task> start, string description)
    {
        try { await start(); }
        catch (NotSupportedException) { Console.WriteLine($"ok {description}"); return; }
        throw new InvalidOperationException(description);
    }

    // Another start removes an expired preparation while cleanup waits for that row. Cleanup must still remove the other one.
    private static async Task PruneBesideAnotherRemovalAsync(Func<KernelDb> open, Contract.BoundScope scope, string reference, CancellationToken stop)
    {
        var second = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        await using var other = open();
        while (!await other.Database.SqlQuery<bool>($"""
                   SELECT "Deadline" < (extract(epoch from clock_timestamp()) * 1000)::bigint AS "Value"
                   FROM "FoundationPreparedRootStarts" WHERE "Reference" = {reference}
                   """).SingleAsync(stop))
            await Task.Delay(20, stop);
        Require(await other.Database.ExecuteSqlAsync($"""
            INSERT INTO "FoundationPreparedRootStarts"
            SELECT (jsonb_populate_record(p, jsonb_build_object('Reference', {second}))).*
            FROM "FoundationPreparedRootStarts" p WHERE p."Reference" = {reference}
            """, stop) == 1, "a second preparation expired at the same moment");

        await using var removal = await other.Database.BeginTransactionAsync(stop);
        await other.Database.ExecuteSqlAsync($"""DELETE FROM "FoundationPreparedRootStarts" WHERE "Reference" = {second}""", stop);
        var pruned = PostgresPreviewHosting.PrunePreparedStartsAsync(open, scope, stop);
        await using (var observer = open())
            while (!pruned.IsCompleted && !await observer.Database.SqlQueryRaw<bool>("""
                       SELECT EXISTS (SELECT 1 FROM pg_stat_activity
                           WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%FoundationPreparedRootStarts%') AS "Value"
                       """).SingleAsync(stop))
                await Task.Delay(20, stop);
        Require(!pruned.IsCompleted, "cleanup waits for the start that removes the same preparation");
        await removal.CommitAsync(stop);
        Require(await pruned == 1, "cleanup removes the remaining expired preparation after another start removed one");
    }

    // Forwards each reply to the edge, and records, by the response's text, how many of its tenant's roots had committed
    // Finished when the owner sent it: a response released after its turn's commit counts its own root.
    private sealed class CommitWitness(Func<KernelDb> open, IReplyTransport edge) : IReplyTransport
    {
        internal System.Collections.Concurrent.ConcurrentDictionary<string, int> Sends { get; } = new(StringComparer.Ordinal);

        public void Send(string node, Reply reply)
        {
            if (reply is { Channel: Request.Response, Item: JsonNode item, Tenant: { } tenant } &&
                Values.To<HttpResponse>(item) is { Body: JsonValue body } && body.TryGetValue<string>(out var text))
                Sends.TryAdd(text, Finished(tenant));
            edge.Send(node, reply);
        }

        internal int Finished(string tenant)
        {
            using var db = open();
            return db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM "Instances" i JOIN "FoundationRootBirths" b ON b."Reference" = i."FoundationReference"
                WHERE b."Tenant" = {tenant} AND i."Status" = {(int)InstanceStatus.Finished}
                """).Single();
        }
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine($"ok {description}");
    }
}
