using Kernel.Foundation.InMemory;
using Kernel.Native;
using MongoDB.Bson;
using MongoDB.Driver;
using Contract = Kernel.Foundation.Contracts;
using PublicActor = Kernel.WorkflowActor.WorkflowActor;

namespace Kernel.Mongo.Run;

internal static class NativeJobResultChecks
{
    private sealed record Job(Contract.ActorRef Actor, string Key, string? Arguments) : Contract.IJob
    {
        public string AttemptId => "attempt-1";
        public int AttemptNumber => 1;
        public long? Deadline => null;
    }

    private sealed class ObservingActor(PublicActor inner) : Contract.IActorType
    {
        internal string? ResultId { get; private set; }
        public string Type => inner.Type;
        public bool Withholds(Contract.ActorHeader header) => inner.Withholds(header);
        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            if (turn.Inbox is [{ Kind: Kinds.JobFinished } message]) ResultId = message.Id;
            return inner.TurnAsync(turn, token);
        }
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token) => inner.ExecuteJobAsync(job, token);
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => inner.RestoreWaits(header, state);
        public long TerminalGrowth(Contract.ActorHeader header, string state) => inner.TerminalGrowth(header, state);
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => inner.ProtectsDeletion(header, state, now);
    }

    internal static async Task RunAsync(string connection, MongoStoreOptions options)
    {
        var name = "knativeresult_" + Guid.NewGuid().ToString("N");
        var staged = options with { JobGenerations = true, ScopedJobRoots = true, ScopedJobResults = true,
            ScopedJobSuspend = true, ApplyJobSuspend = true, ScopedJobResume = true };
        using var first = MongoProvider.Client(connection, "native-birth");
        using var restart = MongoProvider.Client(connection, "native-successor");
        var db = new MongoStore(first, name, staged);
        var cold = new MongoStore(restart, name, staged);
        var scope = new Contract.BoundScope("preview");
        var lease = TimeSpan.FromMinutes(1);
        var workflow = Wf.Workflow("calls", Wf.Parallel("both", null, Wf.Call("left", "left"), Wf.Call("right", "right")));
        PublicActor Host() => new([new NativeExecutionModel(new WorkflowRegistry().Add(workflow))]);
        var model = Host();
        try
        {
            await db.CreateAsync(1);
            var start = PublicActor.Start(NativeExecutionModel.Start(workflow.Id));
            var reference = (await db.AdmitJobRootAsync(scope, "start", new(start.Type, start.TypeData, start.Input), lease)).Reference;
            var target = new Contract.ActorRef(reference);
            var creator = (await cold.PendingJobRootAsync(scope, reference))!;
            await using var firstWorker = new Worker("first", 0, db, new WorkflowInstance([]));
            await using var active = (await new DurableHost([firstWorker]).ActivateAsync(0))!;
            var fence = firstWorker.Fences.Single();
            var firstHeader = new Contract.ActorHeader(target, model.Type, scope.Tenant, Contract.ActorStatus.Running,
                null, null, null, start.TypeData, new Dictionary<string,string>());
            var birth = await ActorAdapter.StageRootJobTurnAsync(model, firstWorker, firstHeader, null, creator, default);
            Check((await db.CommitFirstJobRootAsync(scope, reference, creator, fence, lease, birth)).Landed,
                "the real Native parallel activity committed its initial checkpoint and its two issued jobs");
            var born = (await cold.ReadJobRootCheckpointAsync(scope, reference))!;
            var initial = Json.Read<NativeState>(born.Image.State!);
            var positive = born.Tickets.Single(m => m.JobGeneration == 1);
            var sibling = born.Tickets.Single(m => m.JobGeneration == 0);
            var pendingJob = positive.Read<JobTicket>();
            var frame = initial.Waits.Single(p => p.Value.Job?.Key == pendingJob.Key);
            var node = initial.Frames[frame.Value.Frame].Node;
            Check(initial.Waits.Count == 2 && born.Image.Labels["version"] == "14" && born.Image.NextJobGeneration == 2,
                "the cold model state contains both real waiting frames and the exact positive-generation ticket");
            fence = fence with { Position = born.Journal.Position };
            var ingress = cold.JobRootControls((_,_) => true, lease);
            async Task Control(string kind, long revision, string? alreadyAdmitted = null)
            {
                var id = alreadyAdmitted ?? kind;
                var receipt = await ingress.SendAsync(scope, new Contract.Target.Ref(target), id, kind);
                var item = await db.ReadDueRootControlAsync(scope, reference, withholds: model.Withholds);
                Check(receipt.Outcome == (alreadyAdmitted is null ? Contract.AdmissionOutcome.Accepted : Contract.AdmissionOutcome.Duplicate) &&
                    receipt.Actor == target && item?.Kind == kind && item.Id == id &&
                    (await db.ApplyJobRootControlAsync(scope, reference, item.InboxKey, revision, fence, lease,
                        (h,r,m,ct) => ActorAdapter.StageRootControlAsync(model, firstWorker, h, r, m, ct), model.Withholds)).Landed,
                    "the actor applies its creation-pinned " + kind);
            }
            await Control(Kinds.Suspend, 1);
            await ingress.SendAsync(scope, new Contract.Target.Ref(target), "wake-first", Kinds.Resume);
            await ingress.SendAsync(scope, new Contract.Target.Ref(target), "another-control", Kinds.Resume);
            var result = await model.ExecuteJobAsync(new Job(target, pendingJob.Key, pendingJob.Arguments), default);
            var mint = new DurableTurn(new TurnInput(firstWorker, new Slot { Loaded = true, Row = birth.Row },
                birth.Instance, [], 0, null, 0), foundation: true);
            mint.ReportFoundationJobResult(new(pendingJob.Key, Json.Write(result), null), positive.JobGeneration);
            var completion = mint.Seal(mint.Outcome(InstanceStatus.Running), birth.Row!, birth.Row!.State, null).Sent.Single();
            Check((await db.SettleSuspendedJobAsync(scope, reference, 2, completion, fence, lease)).Landed &&
                !(await db.SettleSuspendedJobAsync(scope, reference, 2, completion, fence, lease)).Landed,
                "the executed job settles once against its issued ticket while the public actor is suspended");
            var selected = completion.InboxKey;
            int visits = 0;
            async ValueTask<TurnCommit> Receive(Contract.IActorType actor, Worker worker, Contract.ActorHeader h, InstanceRow row, Message msg, CancellationToken ct)
            {
                visits++;
                return await ActorAdapter.StageRootJobTurnAsync(actor, worker, h, row, msg, ct);
            }
            Check(!(await cold.ApplyJobRootResultAsync(scope, reference, selected, 2, fence, lease, model.Withholds,
                (h,r,m,ct) => Receive(model, firstWorker, h,r,m,ct))).Landed && visits == 0,
                "a durable result cannot enter the suspended model");
            await Control(Kinds.Resume, 2, "wake-first");
            Check(!(await cold.ApplyJobRootResultAsync(scope, reference, selected, 3, fence, lease, model.Withholds,
                (h,r,m,ct) => Receive(model, firstWorker, h,r,m,ct))).Landed && visits == 0,
                "a running owner applies the earlier eligible control before the result");
            await Control(Kinds.Resume, 3, "another-control");
            await active.DisposeAsync();
            await using var successor = new Worker("next", 0, cold, new WorkflowInstance([]));
            await using var resumed = (await new DurableHost([successor]).ActivateAsync(0))!;
            var current = successor.Fences.Single();
            var fresh = new ObservingActor(Host());
            var before = (await cold.ReadJobRootCheckpointAsync(scope, reference))!;
            var nextIngress = cold.JobRootControls((_,_) => true, lease);
            await nextIngress.SendAsync(scope, new Contract.Target.Ref(target), "after-result", Kinds.Suspend);
            Task<Committed> Apply(PartitionFence owned) => cold.ApplyJobRootResultAsync(scope, reference, selected, 4, owned, lease,
                fresh.Withholds, (h,r,m,ct) => Receive(fresh, successor, h,r,m,ct));
            Check(!(await Apply(fence)).Landed && (await cold.ReadJobRootCheckpointAsync(scope, reference))!.Image.Revision == 4,
                "an old owner cannot publish an application or consume the durable result");
            // A duplicate journal index value fails after the row replacement and result delete have been staged.
            var journal = cold.Database.GetCollection<BsonDocument>("journal");
            var fault = await journal.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(new BsonDocument("instance", 1),
                new CreateIndexOptions { Unique = true, Name = "one_row_fixture" }));
            try
            {
                await Apply(current);
                throw new InvalidOperationException("The duplicate journal entry did not roll back.");
            }
            catch (StoreException e) when (e.Failure == Failure.Definite) { }
            finally { await journal.Indexes.DropOneAsync(fault); }
            var rolled = (await db.ReadJobRootCheckpointAsync(scope, reference))!;
            Check(rolled.Image.State == before.Image.State && rolled.Image.Jobs == before.Image.Jobs && rolled.Image.Revision == 4 &&
                rolled.Results.Single().InboxKey == selected && rolled.Journal == before.Journal &&
                (await cold.ProjectedAsync(0)).Written == current.Position,
                "a failed application restores the pending result, both wait registrations, original state and journal position");
            // The owner can enter the model at preparation and lose the model before the fence.
            // Only the transaction sees the incompatible host. Keep the original result for its compatible retry.
            Contract.IActorType available = fresh;
            var entered = visits;
            var declined = await cold.ApplyJobRootResultAsync(scope, reference, selected, 4, current, lease,
                h => available.Withholds(h), async (h,r,m,ct) =>
                {
                    var stagedTurn = await Receive(available, successor, h,r,m,ct);
                    available = new PublicActor([]);
                    return stagedTurn;
                });
            Check(!declined.Landed && visits == entered + 1,
                "the fenced application declines a result that the model staged before its host became incompatible");
            var retained = (await db.ReadJobRootCheckpointAsync(scope, reference))!;
            Check(retained.Image.Revision == before.Image.Revision && retained.Image.State == before.Image.State &&
                retained.Image.Jobs == before.Image.Jobs && retained.Image.NextJobGeneration == before.Image.NextJobGeneration &&
                retained.Results.SequenceEqual(before.Results) && retained.Tickets.SequenceEqual(before.Tickets) &&
                retained.Journal == before.Journal && (await db.ProjectedAsync(0)).Written == current.Position,
                "the commit-time eligibility refusal retains the authenticated result, sibling, registry, revision, state and journal position");
            var marker = await cold.Database.GetCollection<BsonDocument>("meta").Find(new BsonDocument("_id", "partitions")).SingleAsync();
            var expectedHandle = FoundationRootCreator.MessageHandle(marker["rootIssuer"].AsBsonBinaryData.Bytes, "inbox:" + selected.Id);
            Check((await Apply(current)).Landed && fresh.ResultId == expectedHandle, "the successor supplies the issuer's stable opaque result handle to the public turn");
            var checkpoint = (await db.ReadJobRootCheckpointAsync(scope, reference))!;
            var applied = Json.Read<NativeState>(checkpoint.Image.State!);
            Check(checkpoint.Image.Revision == 5 && checkpoint.Image.NextJobGeneration == 2 && checkpoint.Results.Count == 0 &&
                checkpoint.Tickets.Single().InboxKey == sibling.InboxKey && JobRegistry.Read(checkpoint.Image.Jobs).Single() ==
                    new JobRegistration(sibling.Read<JobTicket>().Key, 0) &&
                applied.Waits.Count == 1 && !applied.Waits.ContainsKey(frame.Key) && applied.Results[node]!.GetValue<string>() == "answer of " + node &&
                checkpoint.Journal.Revision == 5 && checkpoint.Journal.Position == current.Position + 1,
                "the exact waiting frame accepts its result at revision five and only its sibling remains waiting");
            var entries = visits;
            Check(!(await Apply(current with { Position = checkpoint.Journal.Position })).Landed && entries == visits &&
                (await db.ReadJobRootCheckpointAsync(scope, reference))!.Journal == checkpoint.Journal &&
                (await db.ReadDueRootControlAsync(scope, reference, withholds: fresh.Withholds))?.Id == "after-result",
                "a replay leaves the committed application alone and the later operator input is now eligible");
        }
        finally { await first.DropDatabaseAsync(name); }
    }

    private static void Check(bool ok, string fact)
    {
        if (!ok) throw new InvalidOperationException(fact);
        Console.WriteLine("ok " + fact);
    }
}
