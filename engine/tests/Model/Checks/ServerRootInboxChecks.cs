using System.Text.Json;
using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class ServerRootInboxChecks
{
    internal static async Task<int> RunAsync()
    {
        var connection = ServerDatabase.Connection;
        var options = new DbContextOptionsBuilder<EngineDb>().UseServer(connection).Options;
        EngineDb Context(DbContextOptions<EngineDb> configuration) =>
            ServerHosting.CreateContext(configuration, new Probe().Type);
        EngineDb Open() => Context(options);
        EfStore Store() => new(Open);
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var stop = budget.Token;
        await using (var db = Open())
            Check(await ServerDatabase.IsEmptyAsync(db, stop), "the inbox fixture starts with a fresh database");
        var store = Store();
        await ProductStore.PrepareAsync(Open, stop);
        var admission = new RootAdmission(Open, TimeSpan.FromHours(1));
        var blue = EmbeddedActorTenant.Bind("inbox-blue");
        var red = ContractScopes.Bind("inbox-red");
        var probe = new Probe();
        var read = await ProductStore.OpenReadsAsync(store, Open, stop, pageSize: 1);
        var ingress = ProductStore.OpenIngress(Open, probe.Type, (scope, _) => scope == blue,
            (scope, _) => scope == blue);
        var actor = await Birth(blue, "subject");
        var sibling = await Birth(blue, "sibling");
        var foreign = await Birth(red, "foreign");
        var beforeBirth = await read.InboxAsync(blue, sibling, cancellationToken: stop);
        var future = beforeBirth.AsOf + 120_000;
        Check(await Send(blue, sibling, "sibling-input", "work", null, future) is { Outcome: ActorCore.AdmissionOutcome.Accepted } &&
            (await read.InboxAsync(blue, sibling, cancellationToken: stop)).Items.Count == 0,
            "an admitted direct input stays invisible until its creator commits a checkpoint");

        long firstEpoch;
        ActorCore.Page<ActorCore.DeliveryView> first;
        const string kind = "escaped\0kind";
        await using (var owner = await Own("inbox-original"))
        {
            await Drive(owner, async () => await read.GetAsync(blue, actor, stop) is not null &&
                await read.GetAsync(blue, sibling, stop) is not null && await read.GetAsync(red, foreign, stop) is not null);
            firstEpoch = owner.Epoch;
            var databaseTime = (await read.InboxAsync(blue, actor, cancellationToken: stop)).AsOf;
            Check(await Send(blue, actor, "first", kind, "body", 0) is { Outcome: ActorCore.AdmissionOutcome.Accepted } &&
                await Send(blue, actor, "later", "timer", new string('p', 500_000) + "\0🌐", future) is { Outcome: ActorCore.AdmissionOutcome.Accepted } &&
                await Send(red, foreign, "foreign-input", "work", null, future) is { Outcome: ActorCore.AdmissionOutcome.Accepted },
                "the subject and foreign root admit their queued inputs");
            first = await read.InboxAsync(blue, actor, cancellationToken: stop);
            Check(first is { Items: [{ Id: "first", Kind: kind, Due: 0, Sender: null, State: ActorCore.DeliveryState.Pending, Attempts: 0 }],
                    Next: not null } && first.Items[0].Handle.Length == 65 && first.Items[0].Size > 4 && first.AsOf >= databaseTime,
                "a pending page reports the public id, escaped kind, explicit zero due and database time");
            Check((await read.InboxAsync(red, actor, cancellationToken: stop)).Items.Count == 0 &&
                (await read.InboxAsync(blue, foreign, cancellationToken: stop)).Items.Count == 0 &&
                (await read.InboxAsync(blue, sibling, cancellationToken: stop)).Items is [{ Id: "sibling-input" }] &&
                (await read.InboxAsync(blue, new("unissued"), cancellationToken: stop)) is { Items.Count: 0, AsOf: > 0 },
                "unissued and foreign references return empty pages and sibling queues stay separate");
            var saved = first.Next ?? throw new InvalidOperationException("The first inbox page did not issue a continuation.");
            var altered = (saved.Value[0] == 'A' ? 'B' : 'A') + saved.Value[1..];
            Check(await RejectToken(red, actor, saved) && await RejectToken(blue, sibling, saved) &&
                await RejectToken(blue, actor, new(altered)),
                "a cursor cannot continue a different tenant, actor or altered page");
            var later = await read.InboxAsync(blue, actor, first.Next, stop);
            Check(later is { Items: [{ Id: "later", Kind: "timer", State: ActorCore.DeliveryState.Pending }], Next: null } &&
                later.Items[0].Due == future && later.Items[0].Size >= 500_000 && later.Items[0].Handle != first.Items[0].Handle,
                "the next page returns future-message metadata and the size of its stored envelope");
        }

        var reopened = await ProductStore.OpenReadsAsync(Store(), Open, stop, pageSize: 1);
        Check((await reopened.InboxAsync(blue, actor, cancellationToken: stop)).Items[0].Handle == first.Items[0].Handle &&
            (await reopened.InboxAsync(blue, actor, first.Next, stop)).Items is [{ Id: "later" }],
            "a new reader opens the saved page and stable handle from the stored issuer");
        await using (var successor = await Own("inbox-successor"))
        {
            Check(successor.Epoch > firstEpoch, "the real Worker takes a new epoch");
            await Drive(successor, async () => (await reopened.InboxAsync(blue, actor, cancellationToken: stop)).Items is [{ Id: "later" }]);
            await using var db = Open();
            var image = (await store.ReadFirstRootAsync(blue.Tenant, actor.Id, stop))!;
            Check(image.Revision == 2 && await db.Messages.AsNoTracking().AnyAsync(row => row.Target == image.Actor.Id && row.Done, stop) &&
                (await reopened.InboxAsync(blue, actor, first.Next, stop)).Items is [{ Id: "later" }],
                "a committed input is absent from inspection while its deduplication row remains");

            var selected = (await reopened.GetAsync(blue, actor, stop))!;
            var operation = new ActorCore.OperatorCommand(selected.Selection, ThenDelete: true, ExpectedTarget: actor);
            var applied = await ingress.SendAsync(blue, new ActorCore.Target.Ref(actor), "retire", ActorCore.Kinds.Terminate,
                JsonSerializer.Serialize(operation), cancellationToken: stop);
            var current = await reopened.InboxAsync(blue, actor, cancellationToken: stop);
            Check(applied is { Outcome: ActorCore.AdmissionOutcome.Accepted } && current.Next is not null &&
                (await reopened.InboxAsync(blue, actor, current.Next, stop)).Items is [{ Id: "retire", Kind: ActorCore.Kinds.Terminate }],
                "the inbox exposes the admitted operator id and kind without exposing its internal bound selection");
            var deadline = current.AsOf + 15_000;
            var padded = await admission.AdmitRootOperatorAsync(blue.Tenant, actor.Id, "padded", Kinds.Terminate, null,
                null, stop, selected.Selection, reply: new($"probe-edge| +00{deadline} |probe-registration", deadline));
            var queuedOperator = await reopened.InboxAsync(blue, actor, current.Next, stop);
            Check(padded is { Duplicate: false } && queuedOperator.Next is not null &&
                (await reopened.InboxAsync(blue, actor, queuedOperator.Next, stop)).Items is [{ Id: "padded", Kind: ActorCore.Kinds.Terminate }],
                "inspection accepts the provider's previously readable padded deadline grammar");
            var futureRow = await db.Messages.AsNoTracking().SingleAsync(row => row.Target == image.Actor.Id && row.Due == future, stop);
            await Drive(successor, async () => await reopened.GetAsync(blue, actor, stop) is null);
            Check((await reopened.InboxAsync(blue, actor, cancellationToken: stop)).Items.Count == 0 &&
                (await reopened.InboxAsync(blue, actor, current.Next, stop)).Items.Count == 0 &&
                (await reopened.InboxAsync(blue, sibling, cancellationToken: stop)).Items is [{ Id: "sibling-input" }],
                "retirement hides the exact root and all its pending occurrences without touching a sibling");

            var stale = db.Messages.Where(row => row.Target == futureRow.Target && row.Id == futureRow.Id);
            try
            {
                Check(await stale.ExecuteUpdateAsync(set => set.SetProperty(row => row.Done, false)
                    .SetProperty(row => row.Start, futureRow.Start).SetProperty(row => row.Payload, futureRow.Payload), stop) == 1 &&
                    (await reopened.InboxAsync(blue, actor, cancellationToken: stop)).Items.Count == 0,
                    "a physically pending row for a retired root still cannot enter the read model");
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await using var cleanupDb = Open();
                await cleanupDb.Messages.Where(row => row.Target == futureRow.Target && row.Id == futureRow.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.Done, true)
                        .SetProperty(row => row.Start, (string?)null).SetProperty(row => row.Payload, (string?)null), cleanup.Token);
            }
        }

        await using (var db = Open())
        {
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "elsa_engine_actor" RENAME COLUMN "State" TO "UnavailableState" """, stop);
            try
            {
                Check((await reopened.InboxAsync(blue, sibling, cancellationToken: stop)).Items is [{ Id: "sibling-input" }],
                    "a cold inbox read uses bounded metadata with the actor state column unavailable");
            }
            finally
            {
                await Restore("""ALTER TABLE "elsa_engine_actor" RENAME COLUMN "UnavailableState" TO "State" """);
            }
        }

        await using (var db = Open())
        {
            var protocol = StoreFormat.Current.MessageProtocol;
            var incompatible = checked(protocol + 100);
            try
            {
                Check(await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "elsa_engine_store_version" SET "MessageProtocol" = {incompatible} WHERE "MessageProtocol" = {protocol}
                    """, stop) == 1, "the format fixture advances the expected message protocol");
                await ExpectFormatRefusal("the existing reader refuses a changed format in the page statement");
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "elsa_engine_message" RENAME COLUMN "Kind" TO "OriginalKind" """, stop);
                try
                {
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "elsa_engine_message" ADD COLUMN "Kind" integer NULL""", stop);
                    await ExpectFormatRefusal("the existing reader refuses the changed format after statement analysis fails");
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "elsa_engine_message" DROP COLUMN "Kind" """, stop);
                }
                finally { await Restore("""ALTER TABLE "elsa_engine_message" RENAME COLUMN "OriginalKind" TO "Kind" """); }
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await using var cleanupDb = Open();
                await cleanupDb.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "elsa_engine_store_version" SET "MessageProtocol" = {protocol} WHERE "MessageProtocol" = {incompatible}
                    """, cleanup.Token);
            }
        }
        Check((await reopened.InboxAsync(blue, sibling, cancellationToken: stop)).Items is [{ Id: "sibling-input" }],
            "the restored marker and columns let the original reader serve again");
        await PollCrowdedInboxAsync();
        return 0;

        // To find an earlier command, MySQL reads all that waits for the workflow. An owner that looks for one for each of these messages needs
        // longer than a database command may take, and then never gets past them.
        async Task PollCrowdedInboxAsync()
        {
            const int waiting = 10_000, limit = 500;
            var target = (await store.ReadFirstRootAsync(blue.Tenant, sibling.Id, stop))!.Actor.Id;
            await using var db = Open();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "elsa_engine_message" ("Id", "InboxScope", "Target", "Kind", "Partition", "Due", "Seen", "Attempts", "Trial", "Done", "JobGeneration")
                SELECT 'crowd-' || n, -4, {target}, 'work', 0, 0, 0, 0, 0, false, 0 FROM generate_series(1, {waiting}) n
                """, stop);
            var crowd = db.Messages.Where(row => row.Target == target && row.Due == 0 && !row.Done);
            var arrived = await crowd.OrderBy(row => row.Seq).Select(row => row.Seq).ToListAsync(stop);
            Check(arrived.Count == waiting && (await PollAsync()).SequenceEqual(arrived.Take(limit)),
                $"a poll reads the first {limit} of {waiting} messages that wait for one workflow");
            await db.Database.ExecuteSqlInterpolatedAsync($"""UPDATE "elsa_engine_actor" SET "Suspended" = true WHERE "Id" = {target}""", stop);
            Check((await PollAsync()).Length == 0, "a poll passes over all of them while their workflow is suspended");
            await db.Database.ExecuteSqlInterpolatedAsync($"""UPDATE "elsa_engine_actor" SET "Suspended" = false WHERE "Id" = {target}""", stop);
            var last = arrived[^1];
            await crowd.Where(row => row.Seq < last).ExecuteUpdateAsync(set => set.SetProperty(row => row.Seen, long.MaxValue), stop);
            Check((await PollAsync()).SequenceEqual([last]), "a poll passes over those that the owner has read, and finds the last one");

            async Task<long[]> PollAsync()
            {
                await using var snapshot = await StoreSnapshot.OpenAsync(Open, stop);
                return [.. (await new InboxPoll(snapshot, snapshot.Now, limit).ReadAsync([0], stop)).Select(read => read.Message.Seq)];
            }
        }

        async Task Restore(string sql)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await using var db = Open();
            await db.Database.ExecuteSqlRawAsync(sql, cleanup.Token);
        }

        async Task ExpectFormatRefusal(string description)
        {
            try { await reopened.InboxAsync(blue, sibling, cancellationToken: stop); }
            catch (StoreFormatException) { Console.WriteLine($"ok {description}"); return; }
            throw new InvalidOperationException(description);
        }

        async Task<ActorCore.ActorRef> Birth(ActorCore.BoundScope scope, string id)
        {
            var accepted = await ingress.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "{}")), id,
                ActorCore.Kinds.Start, cancellationToken: stop);
            return accepted.Actor ?? throw new InvalidOperationException("The fixture birth was refused.");
        }

        ValueTask<ActorCore.Admission> Send(ActorCore.BoundScope scope, ActorCore.ActorRef target, string id, string messageKind, string? payload, long due) =>
            ingress.SendAsync(scope, new ActorCore.Target.Ref(target), id, messageKind, payload, new(DueAt: due), stop);

        async Task<Worker> Own(string node)
        {
            var ownerStore = Store();
            var worker = new Worker(node, 0, ownerStore, await ProductStore.BindOwnerAsync(ownerStore, probe, stop));
            var host = new DurableHost([worker]);
            await host.HeartbeatAsync(Defaults.Lease, stop);
            return (Worker?)await host.ActivateAsync(0, stop) ?? throw new InvalidOperationException("The fixture could not take ownership.");
        }

        async Task Drive(Worker worker, Func<Task<bool>> finished)
        {
            while (!await finished())
            {
                await worker.WokenAsync(null, stop);
                await worker.RunAsync(stop);
                stop.ThrowIfCancellationRequested();
            }
        }

        async Task<bool> RejectToken(ActorCore.BoundScope scope, ActorCore.ActorRef target, ActorCore.PageToken token)
        {
            try { await read.InboxAsync(scope, target, token, stop); }
            catch (ArgumentException error) when (error.ParamName == "from") { return true; }
            return false;
        }
    }

    private sealed class Probe : ActorCore.IActorType
    {
        public string Type => "server-inbox-probe";
        public bool Withholds(ActorCore.ActorHeader header) => false;
        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken)
        {
            turn.State = "{}";
            return default;
        }
        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken cancellationToken) => new((object?)null);
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
    }

    private static void Check(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException(description);
        Console.WriteLine($"ok {description}");
    }
}
