using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Elsa.ActorFoundation.TestSupport;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Native.Preview;
using Kernel.Runtime;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using WorkflowActorType = Kernel.WorkflowActor.WorkflowActor;

namespace Kernel.Native.Run;

internal static class InlineRootPromotionChecks
{
    internal static async Task<int> RunAsync(bool postgres, bool fenceInBatch)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var scope = ContractScopes.Bind("inline-proof");
        var directory = postgres ? null : Directory.CreateTempSubdirectory("inline-promotion-");
        try
        {
            var options = new DbContextOptionsBuilder<KernelDb>();
            if (postgres)
                options.UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ??
                    throw new InvalidOperationException("Supply a fresh PostgreSQL fixture."));
            else
                options.UseSqlite(new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(directory!.FullName, "inline-promotion.db"), Pooling = false
                }.ToString());
            RootPublicEventHost host = new(WorkflowActorType.ActorType);
            KernelDb Open() => postgres ? KernelDb.ForRoots(options.Options, host)
                : KernelDb.ForRoots(options.Options, publicEventHost: host);

            var store = new EfStore(Open, postgres, fenceInBatch) { CommitSql = CommitSql.Owned };
            await using (var db = Open())
            {
                if (postgres) Check(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "the promotion fixture uses an empty PostgreSQL database");
                await ProductStore.PrepareAsync(db, token);
            }
            var lease = TimeSpan.FromSeconds(10);
            var fence = await TakeAsync("inline-first");
            byte[] key;
            await using (var db = Open())
                key = postgres ? await PostgresRootAdmission.ReadRootIssuerKeyAsync(db, token)
                    : await SqliteRootAdmission.ReadRootIssuerKeyAsync(db, token);

            var (creator, turn) = Sealed("selected-operation", 1);
            var selected = creator.FoundationRootBinding!.Value.Reference;
            var result = await PromoteAsync(creator, turn, fence, async (offer, ct) =>
            {
                Check(offer.Tenant == scope.Tenant && offer.Actor.Id == selected &&
                    await CountAsync(creator, "elsa_engine_prepared_start", "Actor", ct) == 1 &&
                    await CountAsync(creator, "elsa_engine_root", "Actor", ct) == 0 &&
                    await store.ReadFirstRootAsync(scope.Tenant, selected, ct) is null,
                    "the callback sees committed preparation and no admitted run");
                return true;
            });
            Check(result is { Landed: true } &&
                await store.ReadFirstRootAsync(scope.Tenant, selected, token) is { Revision: 1, Status: InstanceStatus.Running } &&
                await store.ReadFirstRootAsync("other-tenant", selected, token) is null &&
                await CountAsync(creator, "elsa_engine_subscription", "Actor", token) == 1 &&
                await CountAsync(creator, "elsa_engine_journal", "Actor", token) == 1 &&
                await CountAsync(creator, "elsa_engine_message", "Target", token) == 0 &&
                await CountAsync(creator, "elsa_engine_prepared_start", "Actor", token) == 0 &&
                await store.ReadRootSequencedJournalAsync(scope.Tenant, selected, 0, null, 16, token) is
                    { CapturedFromStart: true, RetainedFromSequence: 1, Items.Count: 2 },
                "the exact actor, revision, wait and journal commit without a replay creator");

            fence = fence with { Position = fence.Position + 1 };
            var (rejected, rejectedTurn) = Sealed("rejected-material", 1);
            Check(await PromoteAsync(rejected, rejectedTurn, fence, (_, _) => ValueTask.FromResult(false)) is { Landed: false } &&
                await CountAsync(rejected, "elsa_engine_prepared_start", "Actor", token) == 0 &&
                await CountAsync(rejected, "elsa_engine_root", "Actor", token) == 0 &&
                await CountAsync(rejected, "elsa_engine_actor", "Id", token) == 0,
                "a definitive protector refusal disarms the exact stage without admitting the actor");

            var (duplicate, duplicateTurn) = Sealed("selected-operation", 1);
            Check(await PromoteAsync(duplicate, duplicateTurn, fence, (_, _) => ValueTask.FromResult(true)) is { Landed: false } &&
                await CountAsync(duplicate, "elsa_engine_root", "Actor", token) == 0 &&
                await CountAsync(duplicate, "elsa_engine_actor", "Id", token) == 0 &&
                await CountAsync(duplicate, "elsa_engine_subscription", "Actor", token) == 0 &&
                await CountAsync(duplicate, "elsa_engine_journal", "Actor", token) == 0,
                "a live competing receipt rolls back every promoted row");

            var (stale, staleTurn) = Sealed("stale-owner", 1);
            var staleFence = fence;
            Check(await PromoteAsync(stale, staleTurn, staleFence, async (_, ct) =>
            {
                await store.ReleaseAsync(staleFence.Partition, staleFence.Epoch, ct);
                fence = await TakeAsync("inline-successor");
                return true;
            }) is { Landed: false } &&
                await CountAsync(stale, "elsa_engine_root", "Actor", token) == 0 &&
                await CountAsync(stale, "elsa_engine_actor", "Id", token) == 0 &&
                await CountAsync(stale, "elsa_engine_subscription", "Actor", token) == 0 &&
                await CountAsync(stale, "elsa_engine_journal", "Actor", token) == 0,
                "owner movement during executable protection leaves no durable continuation");
            await store.ReleaseAsync(fence.Partition, fence.Epoch, token);
            fence = await TakeAsync("inline-stage-change");
            var (changed, changedTurn) = Sealed("changed-stage-revision", 2);
            Check(await PromoteAsync(changed, changedTurn, fence, async (offer, ct) =>
            {
                await using var db = Open();
                return await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "elsa_engine_prepared_start" SET "FirstRevision" = 3 WHERE "Reference" = {offer.Actor.Id}
                    """, ct) == 1;
            }) is { Landed: false } &&
                await CountAsync(changed, "elsa_engine_actor", "Id", token) == 0 &&
                await CountAsync(changed, "elsa_engine_journal", "Actor", token) == 0,
                "a changed physical first revision cannot consume a previously authenticated preparation");
            await store.ReleaseAsync(fence.Partition, fence.Epoch, token);
            await QualifyLaterNativeAsync();
            return 0;

            async Task<PartitionFence> TakeAsync(string node) =>
                (await store.TakeAsync(0, node, lease, token))?.For(0) ??
                throw new InvalidOperationException("The fixture could not take the owner fence.");

            ValueTask<Committed> PromoteAsync(Message message, TurnCommit sealedTurn, PartitionFence owned, ProtectRootStartAsync protect) =>
                store.PromoteInlineRootAsync(scope, message, sealedTurn, owned, lease, TimeSpan.FromHours(1), protect, token);

            async Task QualifyLaterNativeAsync()
            {
                var workflow = new Workflow("inline-native", TestWf.Sequence("steps", TestWf.WriteLine("before", "volatile work"),
                    TestWf.Delay("one", 100), TestWf.Delay("two", 100), TestWf.Event("wait", "resume"), TestWf.WriteLine("after", "cold work")))
                    { ExecutableSelection = "private-125-material" };
                var shortWait = new Workflow("inline-wait", TestWf.Event("event", "no-message")) { ExecutableSelection = "private-125-wait" };
                var pure = new Workflow("inline-pure", TestWf.WriteLine("pure", "pure work")) { ExecutableSelection = "private-125-pure" };
                var longTimer = new Workflow("inline-long-timer", TestWf.Sequence("run", TestWf.Delay("long", 2_800),
                    TestWf.WriteLine("finish", "durable timer finished"))) { ExecutableSelection = "private-125-timer" };
                var earlyTimers = new Workflow("inline-earlier-timer", TestWf.Parallel("both", null,
                    TestWf.Delay("first", 100), TestWf.Delay("earlier", 1_100))) { ExecutableSelection = "private-125-earlier-timer" };
                var job = TestWf.Job<CallService>("timed", TimeSpan.FromSeconds(3));
                job.Inputs.Add("Service", "inline-service");
                job.Inputs.Add("Milliseconds", 250);
                var timedJob = new Workflow("inline-timed", TestWf.Sequence("run", TestWf.Delay("short", 50), job,
                    Wf.SetOutput("job-output", "result", Binding.Result("timed")))) { ExecutableSelection = "private-125-timed" };
                var terminal = new Workflow("inline-terminal", TestWf.Sequence("run", TestWf.Delay("short", 50),
                    TestWf.Node<FinishAcrossCutoff>("finish-across-cutoff"),
                    Wf.SetOutput("set-output", "result", "committed terminal"))) { ExecutableSelection = "private-125-terminal" };
                var cancelled = new Workflow("inline-cancelled", TestWf.Sequence("run", TestWf.Delay("short", 50),
                    TestWf.Node<CancelAcrossCutoff>("cancel-across-cutoff"),
                    Wf.SetOutput("set-output", "result", "after the cancel"))) { ExecutableSelection = "private-125-cancelled" };
                var cancelledWait = new Workflow("inline-cancelled-wait", TestWf.Parallel("fork", null, TestWf.Event("event", "never"),
                    TestWf.Node<CancelNow>("cancel-now"))) { ExecutableSelection = "private-125-cancelled-wait" };
                // Each of these recalls the timer of its other branch, sent by an in-memory turn and still pending.
                Workflow Recalling(string name, bool acrossCutoff, Node last) => new("inline-recall-" + name, TestWf.Sequence("run",
                    TestWf.Parallel("race", 1, TestWf.Delay("recalled", 1_380), acrossCutoff
                        ? TestWf.Sequence("winner", TestWf.Delay("short", 50), TestWf.Node<HoldAcrossCutoff>("hold"))
                        : TestWf.Delay("short", 50)), last)) { ExecutableSelection = "private-125-recall-" + name };
                var cancelledRecallInMemory = Recalling("cancelled-in-memory", false, TestWf.Node<CancelNow>("last"));
                var finishedRecallInMemory = Recalling("finished-in-memory", false, Wf.SetOutput("last", "result", "finished"));
                var cancelledRecall = Recalling("cancelled", true, TestWf.Node<CancelNow>("last"));
                var finishedRecall = Recalling("finished", true, Wf.SetOutput("last", "result", "finished"));
                var faultedRecall = Recalling("faulted", true, TestWf.Node<FaultNow>("last"));
                // The run waits for one of the children its cancelling turn starts, and not for the other.
                Workflow StartingChild(string name, bool wait) => new("inline-cancelled-" + name, TestWf.Sequence("run", TestWf.Delay("short", 50),
                    TestWf.Parallel("fork", null, TestWf.Dispatch("dispatch", "inline-selected-child", wait: wait), TestWf.Node<CancelNow>("cancel-now"))))
                    { ExecutableSelection = "private-125-cancelled-" + name };
                var cancelledAttached = StartingChild("attached", wait: true);
                var cancelledDetached = StartingChild("detached", wait: false);
                var waitingRecall = Recalling("waiting", true, TestWf.Event("last", "no-message"));
                var selectedChild = new Workflow("inline-selected-child", Wf.SetOutput("child", "value", "selected inline child"))
                    { ExecutableSelection = "private-125-child" };
                var parent = new Workflow("inline-parent", TestWf.Sequence("run", TestWf.Delay("short", 60),
                    TestWf.Dispatch("dispatch", selectedChild.Id, wait: true), Wf.SetOutput("parent", "result", Binding.Result("dispatch", "Output.value"))))
                    { ExecutableSelection = "private-125-parent" };
                var parkWorkflow = new Workflow("inline-park", TestWf.Sequence("run", TestWf.WriteLine("once", "before inline Park"), TestWf.Delay("failed-timer", 90),
                    TestWf.Container<FailAfterLocalTimer>("trigger-failure"), TestWf.WriteLine("after", "after inline Park")))
                    { ExecutableSelection = "private-125-park" };
                var initialParkWorkflow = new Workflow("inline-park-first", TestWf.Sequence("run", TestWf.Container<FailInitialTurn>("first-failure"),
                    Wf.SetOutput("result", "input", Binding.Var("input", "marker")))) { ExecutableSelection = "private-125-initial-park" };
                var orderedParkWorkflow = new Workflow("inline-park-ordered", TestWf.Parallel("fork", null,
                    TestWf.Sequence("left", TestWf.Delay("left-timer", 90), TestWf.Container<FailOrderedTurn>("ordered-failure"), TestWf.WriteLine("left-output", "left after recovery")),
                    TestWf.Sequence("right", TestWf.Delay("right-timer", 90), TestWf.WriteLine("right-output", "right after recovery")),
                    TestWf.Sequence("later", TestWf.Delay("later-timer", 1_200), TestWf.WriteLine("later-output", "later after recovery"))))
                    { ExecutableSelection = "private-125-ordered-park" };
                var shortJob = TestWf.Job<ControlledJob>("short-job", TimeSpan.FromMilliseconds(900));
                var catchTimeout = TestWf.Container<DirectApprovalWorkflow.CatchTimeout>("catch-timeout", shortJob);
                var shortJobWorkflow = new Workflow("inline-short-job", TestWf.Sequence("run", catchTimeout,
                    Wf.SetOutput("job-result", "result", Binding.Result("catch-timeout")))) { ExecutableSelection = "private-125-short-job" };
                var mixedJob = TestWf.Job<CallService>("mixed-job", TimeSpan.FromMilliseconds(900));
                mixedJob.Inputs.Add("Milliseconds", 100);
                var mixedMailbox = new Workflow("inline-mixed-mailbox", TestWf.Parallel("parallel", null, TestWf.Delay("independent-timer", 350), mixedJob))
                    { ExecutableSelection = "private-125-mixed-mailbox" };
                Workflow[] inlineWorkflows = [workflow, shortWait, pure, longTimer, earlyTimers, timedJob, terminal, cancelled, cancelledWait, parent,
                    cancelledRecallInMemory, finishedRecallInMemory, cancelledRecall, finishedRecall, faultedRecall, waitingRecall,
                    cancelledAttached, cancelledDetached,
                    parkWorkflow, initialParkWorkflow, orderedParkWorkflow, shortJobWorkflow, mixedMailbox];
                var permittedStarts = inlineWorkflows.ToDictionary(
                    selected => WorkflowActorType.Start(NativeExecutionModel.Start(selected, Modes.Ephemeral)).TypeData,
                    StringComparer.Ordinal);
                var registry = new WorkflowRegistry().Add(selectedChild);
                foreach (var inlineWorkflow in inlineWorkflows) registry.Add(inlineWorkflow);
                var childStart = WorkflowActorType.Start(NativeExecutionModel.Start(selectedChild));
                var model = new NativeExecutionModel(registry, new NativeOptions { UseStructuralJournal = true });
                var actor = new WorkflowActorType([model]);
                var spec = WorkflowActorType.Start(NativeExecutionModel.Start(workflow, Modes.Ephemeral));
                long unwrittenRevision = 0;
                TurnCommit? checkpoint = null;
                var checkpoints = new Dictionary<string, TurnCommit>(StringComparer.Ordinal);
                Message? firstCreator = null;
                PendingRootStart? offered = null;
                string? acceptedWait = null;
                string? refusedWait = null;
                string? refusedActor = null;
                string? protectionDeadline = null;
                var protectorCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var preparedBatchActors = new HashSet<string>(StringComparer.Ordinal);
                var volatileCohorts = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var firstRevisions = new Dictionary<string, long>(StringComparer.Ordinal);
                var childOffers = new Dictionary<string, (PendingChildBirth Offer, string RootIssuance, string Child, int Attempts)>(StringComparer.Ordinal);
                string? refusedParent = null;
                var rateClock = new RootAdmissionPressureChecks.RateClock();
                var pressure = new RootAdmissionPressure(new(2, 1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)),
                    ordinaryCapacity: 1, operatorCapacity: 1, ordinaryRate: new(1, 1), operatorRate: new(1, 1), rateClock);
                var physical = new EfStore(Open, postgres, fenceInBatch)
                    { CommitSql = CommitSql.Owned, ProtectChildBirths = ProtectChildrenAsync, AdmissionPressure = pressure };
                var checkingPressure = false;
                var protectionCalls = 0;
                var protectorOffers = new HashSet<string>(StringComparer.Ordinal);
                var requests = new InlineRootRequests(scope, WorkflowActorType.ActorType, (requested, material) =>
                    permittedStarts.TryGetValue(requested.TypeData, out var selected) &&
                    model.MatchesInlineMaterial(material, selected.Id, selected.Definition, selected.ExecutableSelection),
                    async (offer, ct) =>
                    {
                        lock (protectorOffers) protectorOffers.Add(offer.Actor.Id);
                        if (checkingPressure)
                        {
                            protectionCalls++;
                            return true;
                        }
                        if (offer.Actor.Id == protectionDeadline)
                        {
                            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
                            finally { if (ct.IsCancellationRequested) protectorCancelled.TrySetResult(); }
                            return true;
                        }
                        if (offer.Actor.Id == acceptedWait || offer.Actor.Id == refusedWait)
                        {
                            Check(preparedBatchActors.Contains(acceptedWait!) && preparedBatchActors.Contains(refusedWait!),
                                "the owner prepares both inline promotions together before protecting either one");
                            return offer.Actor.Id == acceptedWait;
                        }
                        offered = offer;
                        return firstRevisions.TryGetValue(offer.Actor.Id, out var firstRevision) &&
                            PreparedStartRules.Verify(key, scope, offer.Actor, offer.Issuance) is { } stage &&
                            stage.FirstRevision == firstRevision && await CreateCanReadPreparationAsync(offer, stage.Actor, ct);
                    });
                await requests.PrepareAsync(physical, token);
                var ownerOptions = new WorkerOptions
                {
                    ShortWait = TimeSpan.FromMilliseconds(1_400),
                    OnKeptInMemory = (_, revision) => unwrittenRevision = revision,
                    OnTurn = (instance, messages, _) =>
                    {
                        if (messages.All(message => message.Due is not null)) volatileCohorts[instance.Id] = messages.Select(message => message.InboxKey.Id).ToArray();
                    },
                    OnPreparedCheckpoint = (sealedTurn, _, accepted) =>
                    {
                        if (accepted?.FoundationRootBinding is { } identity)
                        {
                            preparedBatchActors.Add(identity.Reference);
                            if (identity.Reference == refusedWait) refusedActor = identity.Actor;
                        }
                        checkpoint = sealedTurn;
                        checkpoints[sealedTurn.Instance] = sealedTurn;
                        firstCreator = accepted;
                    }
                };
                await physical.PrepareOwnerAsync(token);
                var firstRoots = postgres ? physical.BindWorkerNode(ActorAdapter.RootWithholding(actor, null))
                    : physical.BindSqliteWorkerNode(ActorAdapter.RootWithholding(actor, null));
                var ownerAdapter = new ActorAdapter(physical.WorkerHeaders(firstRoots), actor, physical.RootSelfIssuer, physical.RootJobHandle,
                    rootTimedJobClock: physical.ReadRootTimedJobPublicationTimeAsync, rootTerminalOutputLimit: 1_024);
                await using var owner = Worker.ForNode("inline-promoting-owner", physical, ownerAdapter, ownerOptions);
                requests.Attach(physical, owner, _ => { });
                // The owner's node renews its lease as a host does: a heartbeat after completed passes, at a third of the lease.
                // Without it a slow run reached the later scenarios after the lease expired (#6922). The short-lease case below
                // uses its own owner. A beat also refreshes admission pressure with the fixture's live node count; the rate
                // checks advance their clock far enough that this count does not change them.
                var ownerBeat = new NodeHeartbeat(owner.Node, physical, [owner], lease, lease);
                var lastBeat = Environment.TickCount64;
                Check(await StartAsync("unowned-pressure", pure) is { Disposition: InlineStartDisposition.Unavailable, RefusalReason: null },
                    "a start without an owned fence releases its unused rate reservation");
                Check(await owner.GainAsync(0, token), "the real provider owner claims the inline partition");
                var originalTrace = WriteLine.Out;
                using var trace = new StringWriter();
                WriteLine.Out = trace;
                try
                {
                    await QualifyPressureAsync();
                    (checkpoint, firstCreator) = (null, null);
                    trace.GetStringBuilder().Clear();
                    var firstPosition = owner.PositionOf(0);
                    var admitted = physical.QueueInlineRoot(owner, "later-native", spec, model.CaptureInlineMaterial(workflow)) ??
                        throw new InvalidOperationException("Could not admit the local fixture turn.");
                    var reference = admitted.Reference.Id;
                    var receipt = admitted.Outcome;
                    firstRevisions.Add(reference, 3);
                    await WaitUnwrittenAsync(1);
                    Check(!receipt.IsCompleted && checkpoint is null && await store.ReadFirstRootAsync(scope.Tenant, reference, token) is null,
                        "the first short Delay has no physical checkpoint or receipt");
                    await WaitUnwrittenAsync(2);
                    Check(!receipt.IsCompleted && checkpoint is null && await store.ReadFirstRootAsync(scope.Tenant, reference, token) is null,
                        "the second short Delay still has no physical checkpoint or receipt");
                    await WaitForAsync(receipt);
                    Check(await receipt == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Running) &&
                        checkpoint?.Row?.Revision == 3 && checkpoint?.RootCreator is InlineRootCreatorWitness &&
                        firstCreator?.FoundationRootBinding is { } birth && birth.Reference == reference && offered?.Actor.Id == reference,
                        "the normal owned batch promotes logical revision three under the original authenticated creator");
                    var local = firstCreator!;
                    var address = local.Target;
                    var before = await store.ReadRootSequencedJournalAsync(scope.Tenant, reference, 0, null, 64, token);
                    Check(before is { CapturedFromStart: true, RetainedFromSequence: 1 } && owner.PositionOf(0) == firstPosition + 1 &&
                        before.Items.Count > 2 && before.Items.All(entry => entry.Revision == 3) &&
                        await CountAsync(local, "elsa_engine_journal", "Actor", token) == 1 &&
                        await CountAsync(local, "elsa_engine_message", "Target", token) == 0,
                        "the first physical journal and cursor contain only sealed revision three");
                    var playback = await store.ReadRootPlaybackAsync(scope.Tenant, reference, new(16, null, null, null), token);
                    Check(playback is { Availability: Contract.ActorPlaybackAvailability.Available } &&
                        playback.Items.Count > 0 && playback.Items.All(entry => entry.Revision == 3),
                        "Playback starts at the committed occurrence sequence without pseudo revisions");
                    var listed = await store.ReadRootActorListAsync(scope.Tenant, new(actor.Type, Contract.ActorStatus.Running), default, 16, token);
                    Check(listed.Items.Any(item => item.Reference == reference), "the normal actor list projects the exact promoted run");

                    await using (var db = Open())
                    {
                        Check(await db.Database.SqlQuery<long>($"""
                            SELECT "FirstRevision" AS "Value" FROM "elsa_engine_root" WHERE "Reference" = {reference}
                            """).SingleAsync(token) == 3, "the birth keeps the authenticated first revision");
                    }
                    var beforeMixed = owner.PositionOf(0);
                    var refused = Queue("refused-inline-timer", longTimer);
                    var accepted = Queue("accepted-inline-wait", shortWait);
                    var writeFree = Queue("write-free-inline", pure);
                    acceptedWait = accepted.Reference.Id;
                    refusedWait = refused.Reference.Id;
                    await WaitForAsync(Task.WhenAll(refused.Outcome, accepted.Outcome, writeFree.Outcome));
                    Check(await refused.Outcome is { Disposition: InlineRootDisposition.Refused } &&
                        await accepted.Outcome == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Running) &&
                        await physical.ReadFirstRootAsync(scope.Tenant, refusedWait, token) is null && owner.PositionOf(0) == beforeMixed + 1,
                        "the accepted sibling alone advances the position when the first promotion is refused");
                    await using (var db = Open())
                    {
                        var written = await db.Database.SqlQuery<long>($"""
                            SELECT "Position" AS "Value" FROM "elsa_engine_journal" j JOIN "elsa_engine_root" b ON b."Actor" = j."Actor"
                            WHERE b."Reference" = {acceptedWait}
                            """).SingleAsync(token);
                        var residue = await db.Database.SqlQuery<int>($"""
                            SELECT CAST(count(*) AS integer) AS "Value" FROM (
                                SELECT "Reference" FROM "elsa_engine_prepared_start"
                                UNION ALL SELECT "Reference" FROM "elsa_engine_start_receipt"
                                UNION ALL SELECT "Reference" FROM "elsa_engine_root"
                            ) physical WHERE "Reference" = {refusedWait} OR "Reference" = {writeFree.Reference.Id}
                            """).SingleAsync(token);
                        Check(written == owner.PositionOf(0) && residue == 0 && refusedActor is not null &&
                            !await db.Messages.AnyAsync(message => message.Target == refusedActor, token) &&
                            await writeFree.Outcome == new InlineRootResult(InlineRootDisposition.WriteFree, InstanceStatus.Finished) &&
                            await physical.ReadFirstRootAsync(scope.Tenant, writeFree.Reference.Id, token) is null &&
                            trace.ToString().Split("pure work", StringSplitOptions.None).Length == 2,
                            "the committed journal uses the fenced position and pure completion leaves no durable run or preparation");
                    }
                    await QualifyTerminalAsync();
                    await QualifyCancelledAsync();
                    await QualifyRecallsAsync();
                    var delayed = QueueExpected("long-timer", longTimer, 1);
                    var runningJob = QueueExpected("timed-job", timedJob, 2);
                    await WaitForAsync(Task.WhenAll(delayed.Outcome, runningJob.Outcome));
                    Check(await delayed.Outcome == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Running) &&
                        await physical.ReadFirstRootAsync(scope.Tenant, delayed.Reference.Id, token) is { Revision: 1 },
                        "a long authored Delay promotes on its first turn");
                    var jobCheckpoint = await physical.ReadFirstRootAsync(scope.Tenant, runningJob.Reference.Id, token) ??
                        throw new InvalidOperationException($"The timed job did not promote: {await runningJob.Outcome}.");
                    await using (var db = Open())
                    {
                        var rows = await db.Messages.AsNoTracking().Where(message => message.Target == jobCheckpoint.Actor.Id)
                            .OrderBy(message => message.Seq).ToArrayAsync(token);
                        Check(await runningJob.Outcome == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Running) &&
                            jobCheckpoint is { Revision: 2, NextJobGeneration: 1, Jobs: not null } &&
                            rows is [{ Kind: Kinds.JobDeadline, InboxScope: EfStore.RootTimedJobScope, JobGeneration: 0, Due: > 0 },
                                { Kind: Kinds.Job, InboxScope: EfStore.RootTimedJobScope, JobGeneration: 0, Due: 0 }],
                            "the first durable timed-job checkpoint commits its exact generation, deadline and ticket without a creator row");
                    }
                    await using (CheckJobWorkers.Run(physical, owner, ownerAdapter, scope.Tenant, actor))
                        await WaitForFinishAsync(owner, physical, runningJob.Reference.Id);
                    Check(await physical.ReadFirstRootAsync(scope.Tenant, runningJob.Reference.Id, token) is
                        { Revision: 3, NextJobGeneration: 1, Jobs: null, Status: InstanceStatus.Finished } jobEnd &&
                        await physical.ReadRootTerminalOutputAsync(scope.Tenant, runningJob.Reference.Id, jobEnd.TerminalAt!.Value, true, token) is { Values: not null } jobOutput &&
                        System.Text.Encoding.UTF8.GetString(jobOutput.Values).Contains("answer of inline-service", StringComparison.Ordinal),
                        "the normal owner accepts the job result and stores the terminal output exactly once");
                    var refusedChild = QueueExpected("refused-child", parent, 2);
                    refusedParent = refusedChild.Reference.Id;
                    await WaitForAsync(refusedChild.Outcome);
                    Check(await refusedChild.Outcome is { Disposition: InlineRootDisposition.Refused } &&
                        await physical.ReadFirstRootAsync(scope.Tenant, refusedParent, token) is null &&
                        !await HasChildBirthAsync(childOffers[refusedParent].Offer.Actor, token),
                        "definitive host refusal prevents the parent checkpoint and child birth together");

                    var parkedRun = await QualifyParkAsync();
                    var orderedPark = await QualifyOrderedParkAsync();
                    await QualifyShortJobAsync();
                    var mixed = QueueExpected("mixed-mailbox-promotes", mixedMailbox, 1);
                    unwrittenRevision = 0;
                    await WaitForAsync(mixed.Outcome);
                    var mixedRoot = await physical.ReadFirstRootAsync(scope.Tenant, mixed.Reference.Id, token);
                    Check(await mixed.Outcome == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Running) &&
                        mixedRoot is { Revision: 1, Jobs: not null } && unwrittenRevision == 0,
                        "an independent short timer and job commit together before the job can start");
                    await WaitForFinishAsync(owner, physical, mixed.Reference.Id);
                    var initialPark = Queue("park-before-first-checkpoint", initialParkWorkflow, values: new() { ["marker"] = "original initial input" });
                    firstRevisions.Add(initialPark.Reference.Id, 1);
                    await WaitForAsync(initialPark.Outcome);
                    Check(await initialPark.Outcome == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Faulted) &&
                        await physical.ReadFirstRootAsync(scope.Tenant, initialPark.Reference.Id, token) is
                            { Status: InstanceStatus.Faulted, Revision: 1, ParkAt: > 0, State: null, TerminalAt: null } && FailInitialTurn.Entries == 1,
                        "a first-turn fault commits one null-state Park under the protected material pin");
                    var early = await QualifyEarlierTimerAsync();
                    var parentRun = QueueExpected("accepted-child", parent, 2);
                    await WaitForAsync(parentRun.Outcome);
                    if (!childOffers.TryGetValue(parentRun.Reference.Id, out var protectedChild))
                    {
                        var offerless = await physical.ReadFirstRootAsync(scope.Tenant, parentRun.Reference.Id, token);
                        Check(false, $"the protected parent offers its child before its checkpoint ({await parentRun.Outcome}, " +
                            $"row {(offerless is null ? "absent" : $"{offerless.Status} revision {offerless.Revision}")})");
                    }
                    Check(await parentRun.Outcome == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Running) &&
                        await physical.ReadFirstRootAsync(scope.Tenant, parentRun.Reference.Id, token) is { Revision: 2, Children: { } children } &&
                        ChildRegistry.Read(children) is [var member] && member.Id == protectedChild.Child && protectedChild.Attempts == 2 &&
                        await HasChildBirthAsync(protectedChild.Offer.Actor, token),
                        "the protected first parent checkpoint and exact child creator land atomically after an identical retry");
                    requests.Close();
                    await owner.ReleaseAsync(token);

                    var cold = new EfStore(Open, postgres, fenceInBatch) { CommitSql = CommitSql.Owned };
                    var coldModel = new NativeExecutionModel(new WorkflowRegistry().Add(workflow).Add(longTimer).Add(earlyTimers)
                        .Add(parent).Add(selectedChild).Add(parkWorkflow).Add(initialParkWorkflow).Add(orderedParkWorkflow),
                        new NativeOptions { UseStructuralJournal = true });
                    var coldActor = new WorkflowActorType([coldModel]);
                    await cold.PrepareOwnerAsync(token);
                    var roots = postgres ? cold.BindWorkerNode(ActorAdapter.RootWithholding(coldActor, null))
                        : cold.BindSqliteWorkerNode(ActorAdapter.RootWithholding(coldActor, null));
                    var adapter = new ActorAdapter(cold.WorkerHeaders(roots), coldActor, cold.RootSelfIssuer, cold.RootJobHandle,
                        rootTimedJobClock: cold.ReadRootTimedJobPublicationTimeAsync, rootTerminalOutputLimit: 1_024);
                    var observed = 0;
                    var turns = 0;
                    var replayedOrder = new List<string>();
                    await using var coldOwner = Worker.ForNode("inline-cold-owner", cold, adapter, new WorkerOptions
                    {
                        OnObservedDelivery = _ => observed++,
                        OnTurn = (instance, messages, _) =>
                        {
                            turns++;
                            if (instance.Id == orderedPark.Actor) replayedOrder.AddRange(messages.Where(message => message.Due is not null)
                                .Select(message => message.InboxKey.Id));
                        }
                    });
                    Check(await coldOwner.GainAsync(0, token), "a fresh physical owner claims the promoted root's partition");
                    var input = Durable.Json.Write(new ResumeStimulus("resume"));
                    var resumed = postgres
                        ? await new PostgresRootAdmission(Open, TimeSpan.FromHours(1)).AdmitDirectAsync(scope.Tenant, reference,
                            "resume-inline", NativeKinds.Resume, input, cancellationToken: token) == true
                        : (await new SqliteRootAdmission(Open, TimeSpan.FromHours(1)).SendAsync(scope.Tenant,
                            new(reference), "resume-inline", NativeKinds.Resume, input, null, null, token)).Outcome == Contract.AdmissionOutcome.Accepted;
                    Check(resumed, "trusted ordinary ingress admits the cold continuation");
                    await coldOwner.WokenAsync(address, token);
                    for (var attempt = 0; attempt < 20 &&
                         await cold.ReadFirstRootAsync(scope.Tenant, reference, token) is { Status: InstanceStatus.Running }; attempt++)
                    {
                        token.ThrowIfCancellationRequested();
                        await coldOwner.RunAsync(token);
                    }
                    var settled = await cold.ReadFirstRootAsync(scope.Tenant, reference, token);
                    Check(settled is { Status: InstanceStatus.Finished },
                        $"the cold continuation finishes (checkpoint {settled?.Status}, {observed} observed, {turns} turns, {settled?.Fault})");
                    var after = await cold.ReadRootSequencedJournalAsync(scope.Tenant, reference, before!.UpperSequence, null, 64, token);
                    Check(after is { CapturedFromStart: true } && after.Items.Count > 0 && after.Items.All(entry => entry.Revision == 4) &&
                        trace.ToString().Split("volatile work", StringSplitOptions.None).Length == 2 &&
                        trace.ToString().Split("cold work", StringSplitOptions.None).Length == 2,
                        "a restarted owner appends revision four and does not replay the earlier volatile work");
                    await WaitForFinishAsync(coldOwner, cold, early.Id);
                    await WaitForFinishAsync(coldOwner, cold, delayed.Reference.Id);
                    Check(await cold.ReadFirstRootAsync(scope.Tenant, early.Id, token) is { Revision: 3, Status: InstanceStatus.Finished } &&
                        await cold.ReadFirstRootAsync(scope.Tenant, delayed.Reference.Id, token) is { Revision: 2, Status: InstanceStatus.Finished } &&
                        trace.ToString().Split("durable timer finished", StringSplitOptions.None).Length == 2,
                        "the cold owner authenticates both timer origins and settles each without replaying the creator");
                    await WaitForFinishAsync(coldOwner, cold, parentRun.Reference.Id);
                    Check(await cold.ReadFirstRootAsync(scope.Tenant, parentRun.Reference.Id, token) is
                        { Revision: 3, TerminalAt: { } parentEnd, Status: InstanceStatus.Finished, Children: null } &&
                        await cold.ReadRootTerminalOutputAsync(scope.Tenant, parentRun.Reference.Id, parentEnd, true, token) is { Values: not null } childOutput &&
                        System.Text.Encoding.UTF8.GetString(childOutput.Values).Contains("selected inline child", StringComparison.Ordinal),
                        "a fresh owner resolves the exact selected child and resumes the parent without replaying its creator");
                    await RecoverParkAsync(coldOwner, cold, parkedRun);
                    await RecoverInitialParkAsync(coldOwner, cold, initialPark.Reference);
                    FailOrderedTurn.Allow = true;
                    await AdmitRecoveryAsync(coldOwner, cold, orderedPark.Reference, "recover-ordered-mailbox");
                    EfStore.RootImage? orderedResult;
                    do
                    {
                        await coldOwner.RunAsync(token);
                        await Task.Delay(5, token);
                        orderedResult = await cold.ReadFirstRootAsync(scope.Tenant, orderedPark.Reference.Id, token);
                    } while (orderedResult?.Status != InstanceStatus.Finished);
                    Check(replayedOrder.SequenceEqual(orderedPark.Expected) && FailOrderedTurn.Entries == 2 &&
                        trace.ToString().Split("left after recovery", StringSplitOptions.None).Length == 2 &&
                        trace.ToString().Split("right after recovery", StringSplitOptions.None).Length == 2 &&
                        trace.ToString().Split("later after recovery", StringSplitOptions.None).Length == 2,
                        "cold Recover offers the exact failed cohort and later timer in their original order without losing a branch");
                    await coldOwner.ReleaseAsync(token);

                    var shortLease = TimeSpan.FromMilliseconds(1_200);
                    await using var expiringOwner = Worker.ForNode("inline-protection-deadline", physical,
                        new ActorAdapter(physical.WorkerHeaders(firstRoots), actor, physical.RootSelfIssuer, physical.RootJobHandle,
                            rootTimedJobClock: physical.ReadRootTimedJobPublicationTimeAsync), new WorkerOptions { Lease = shortLease });
                    Check(await expiringOwner.GainAsync(0, token), "a fresh owner claims a short physical lease for the protection deadline");
                    var blocked = Queue("blocked-protection", shortWait, expiringOwner);
                    protectionDeadline = blocked.Reference.Id;
                    using var deadlineCheck = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadlineCheck.CancelAfter(shortLease * 4);
                    while (!blocked.Outcome.IsCompleted)
                        await expiringOwner.RunAsync(deadlineCheck.Token);
                    await protectorCancelled.Task.WaitAsync(deadlineCheck.Token);
                    Check(await blocked.Outcome is { Disposition: InlineRootDisposition.Refused or InlineRootDisposition.OwnershipLost } &&
                        await physical.ReadFirstRootAsync(scope.Tenant, protectionDeadline, token) is null,
                        "the owner lease bounds an unresponsive protector and no continuation is reported committed");
                }
                finally { WriteLine.Out = originalTrace; }

                (Contract.ActorRef Reference, Task<InlineRootResult> Outcome) Queue(string operation, Workflow selected, Worker? target = null, JsonObject? values = null) =>
                    physical.QueueInlineRoot(target ?? owner, operation, WorkflowActorType.Start(NativeExecutionModel.Start(selected, Modes.Ephemeral, values))
                        with { Labels = BirthLabels(selected) },
                        model.CaptureInlineMaterial(selected)) ?? throw new InvalidOperationException("Could not queue an inline workflow.");

                // A published start's birth labels (WorkflowActor.StartPublished): promotion records the executable with the birth.
                static Dictionary<string, string> BirthLabels(Workflow selected) =>
                    new(StringComparer.Ordinal) { ["definition"] = selected.Definition, ["executable"] = selected.Id };

                (Contract.ActorRef Reference, Task<InlineRootResult> Outcome) QueueExpected(string operation, Workflow selected, long revision)
                {
                    var queued = Queue(operation, selected);
                    firstRevisions.Add(queued.Reference.Id, revision);
                    return queued;
                }

                async Task QualifyTerminalAsync()
                {
                    unwrittenRevision = 0;
                    var queued = QueueExpected("terminal-first-write", terminal, 2);
                    await WaitUnwrittenAsync(1);
                    Check(!queued.Outcome.IsCompleted && await physical.ReadFirstRootAsync(scope.Tenant, queued.Reference.Id, token) is null,
                        "the finishing workflow begins with an entirely volatile Delay");
                    // Enter before the cutoff, then let the in-flight turn finish during owner drain.
                    await WaitForAsync(FinishAcrossCutoff.Entered.Task);
                    await Task.Delay(ownerOptions.ShortWait + TimeSpan.FromMilliseconds(25), token);
                    FinishAcrossCutoff.Release.SetResult();
                    await owner.DrainEnteredTurnsAsync(token);
                    var disposition = await queued.Outcome.WaitAsync(token);
                    var row = await physical.ReadFirstRootAsync(scope.Tenant, queued.Reference.Id, token);
                    Check(disposition == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Finished) &&
                        row is
                            { Revision: 2, TerminalRevision: 2, TerminalAt: { } ended, Status: InstanceStatus.Finished } &&
                        await physical.ReadRootTerminalOutputAsync(scope.Tenant, queued.Reference.Id, ended, true, token) is { Values: not null } output &&
                        System.Text.Encoding.UTF8.GetString(output.Values).Contains("committed terminal", StringComparison.Ordinal),
                        $"the first durable terminal checkpoint records its output and terminal time in the same commit ({disposition}, row status {row?.Status}, prepared {checkpoint?.Row?.Status})");
                    await using var births = Open();
                    var executable = await births.Database.SqlQuery<string>($"""
                        SELECT "Executable" AS "Value" FROM "elsa_engine_root" WHERE "Reference" = {queued.Reference.Id}
                        """).SingleAsync(token);
                    var present = await PresentAsync(terminal.Id);
                    var header = (await physical.ReadFirstRootAsync(scope.Tenant, queued.Reference.Id, token))?.Labels;
                    Check(executable == terminal.Id && present is true && header is not null &&
                        header.GetValueOrDefault("executable") == terminal.Id && header.GetValueOrDefault("definition") == terminal.Definition,
                        $"a promoted birth records its executable label, and a finished root that is not retired keeps it present ({executable}, {present})");
                }

                // A step's Cancel (#6739) ends a first turn Cancelled, and the inline commit records that end.
                async Task QualifyCancelledAsync()
                {
                    unwrittenRevision = 0;
                    var queued = QueueExpected("cancelled-first-write", cancelled, 2);
                    await WaitUnwrittenAsync(1);
                    await WaitForAsync(CancelAcrossCutoff.Entered.Task);
                    await Task.Delay(ownerOptions.ShortWait + TimeSpan.FromMilliseconds(25), token);
                    CancelAcrossCutoff.Release.SetResult();
                    await owner.DrainEnteredTurnsAsync(token);
                    var disposition = await queued.Outcome.WaitAsync(token);
                    var row = await physical.ReadFirstRootAsync(scope.Tenant, queued.Reference.Id, token);
                    Check(disposition == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Cancelled) &&
                        row is { Revision: 2, TerminalRevision: 2, TerminalAt: not null, Status: InstanceStatus.Cancelled },
                        $"a first turn that a step cancels commits Cancelled with its terminal time ({disposition}, row status {row?.Status})");

                    // A Cancel that withdraws a wait its own first turn subscribed drops that wait with the turn (#6923): nothing is
                    // left to store, so the start ends Cancelled without a write and the protector is never offered it. A start in
                    // the same batch still completes.
                    var withdrawn = QueueExpected("cancelled-wait", cancelledWait, 1);
                    var beside = QueueExpected("beside-cancelled-wait", shortWait, 1);
                    await WaitForAsync(Task.WhenAll(withdrawn.Outcome, beside.Outcome));
                    Check(await withdrawn.Outcome == new InlineRootResult(InlineRootDisposition.WriteFree, InstanceStatus.Cancelled) &&
                        !ProtectorOffered(withdrawn.Reference.Id) &&
                        await physical.ReadFirstRootAsync(scope.Tenant, withdrawn.Reference.Id, token) is null &&
                        await beside.Outcome == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Running),
                        $"a first turn that a step cancels while withdrawing its own wait ends Cancelled without a write ({await withdrawn.Outcome}, {await beside.Outcome})");

                    // A child the cancelling turn starts and waits for never starts, so nothing is left to store. One it does not
                    // wait for is born in the commit that records the cancelled run.
                    var attachedStart = QueueExpected("cancelled-attached", cancelledAttached, 2);
                    var detachedStart = QueueExpected("cancelled-detached", cancelledDetached, 2);
                    await WaitForAsync(Task.WhenAll(attachedStart.Outcome, detachedStart.Outcome));
                    Check(await attachedStart.Outcome == new InlineRootResult(InlineRootDisposition.WriteFree, InstanceStatus.Cancelled) &&
                        await physical.ReadFirstRootAsync(scope.Tenant, attachedStart.Reference.Id, token) is null,
                        $"a run that a step cancels as it starts a child it waits for leaves no record ({await attachedStart.Outcome})");
                    var detachedRow = await physical.ReadFirstRootAsync(scope.Tenant, detachedStart.Reference.Id, token);
                    Check(await detachedStart.Outcome == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Cancelled) &&
                        detachedRow is { Status: InstanceStatus.Cancelled, Revision: 2 } &&
                        checkpoints.GetValueOrDefault(detachedRow.Actor.Id)?.FoundationRootChildSends is [{ Start.Parent: null }] &&
                        await HasChildBirthAsync(childOffers[detachedStart.Reference.Id].Offer.Actor, token),
                        $"a run that a step cancels as it starts a detached child commits with that child ({await detachedStart.Outcome})");
                }

                // A turn can recall a timer that an earlier turn of its run sent while the run was in memory (#6923). That timer has
                // no row, so nothing of it reaches the store: the run ends without a write, or its first commit lacks the timer.
                async Task QualifyRecallsAsync()
                {
                    var cancelledInMemory = QueueExpected("recall-cancelled-in-memory", cancelledRecallInMemory, 2);
                    var finishedInMemory = QueueExpected("recall-finished-in-memory", finishedRecallInMemory, 2);
                    await WaitForAsync(Task.WhenAll(cancelledInMemory.Outcome, finishedInMemory.Outcome));
                    foreach (var (queued, status) in new[] { (cancelledInMemory, InstanceStatus.Cancelled), (finishedInMemory, InstanceStatus.Finished) })
                        Check(await queued.Outcome == new InlineRootResult(InlineRootDisposition.WriteFree, status) &&
                            !ProtectorOffered(queued.Reference.Id) &&
                            await physical.ReadFirstRootAsync(scope.Tenant, queued.Reference.Id, token) is null,
                            $"a run that recalls an in-memory timer and ends {status} within the window leaves no record ({await queued.Outcome})");

                    foreach (var (workflow, status) in new[] { (cancelledRecall, InstanceStatus.Cancelled),
                        (finishedRecall, InstanceStatus.Finished), (faultedRecall, InstanceStatus.Faulted), (waitingRecall, InstanceStatus.Running) })
                    {
                        HoldAcrossCutoff.Reset();
                        var queued = QueueExpected("recall-" + status, workflow, 2);
                        await WaitForAsync(HoldAcrossCutoff.Entered.Task);
                        await Task.Delay(ownerOptions.ShortWait + TimeSpan.FromMilliseconds(25), token);
                        HoldAcrossCutoff.Release.SetResult();
                        await owner.DrainEnteredTurnsAsync(token);
                        var disposition = await queued.Outcome.WaitAsync(token);
                        var row = await physical.ReadFirstRootAsync(scope.Tenant, queued.Reference.Id, token);
                        await using var db = Open();
                        var pending = row is null ? -1 : await db.Messages.CountAsync(message => message.Target == row.Actor.Id && !message.Done, token);
                        Check(disposition == new InlineRootResult(InlineRootDisposition.Committed, status) &&
                            row is { Revision: 2 } && row.Status == status && pending == 0,
                            $"a run that recalls an in-memory timer past the window commits {status} without it ({disposition}, row status {row?.Status}, {pending} pending)");
                    }
                }

                async Task<Contract.ActorRef> QualifyEarlierTimerAsync()
                {
                    unwrittenRevision = 0;
                    var queued = QueueExpected("promote-earlier-timer", earlyTimers, 2);
                    await WaitUnwrittenAsync(2);
                    Check(!queued.Outcome.IsCompleted && await physical.ReadFirstRootAsync(scope.Tenant, queued.Reference.Id, token) is null,
                        "the first branch finishes without writing its parallel sibling's earlier timer");
                    await Task.Delay(ownerOptions.ShortWait + TimeSpan.FromMilliseconds(25), token);
                    await owner.FlushAsync(token);
                    var outcome = await queued.Outcome;
                    var stored = await physical.ReadFirstRootAsync(scope.Tenant, queued.Reference.Id, token);
                    // The failure names each part this check combines: the latest checkpoint may be another actor's.
                    var own = stored is null ? null : checkpoints.GetValueOrDefault(stored.Actor.Id);
                    await using var births = Open();
                    var birthFirst = await births.Database.SqlQuery<long?>($"""
                        SELECT "FirstRevision" AS "Value" FROM "elsa_engine_root" WHERE "Reference" = {queued.Reference.Id}
                        """).SingleOrDefaultAsync(token);
                    static string Revisions(TurnCommit? prepared) =>
                        string.Join(", ", prepared?.Sent.Select(sent => FoundationSelfSend.AuthoredRevision(sent)) ?? []);
                    Check(outcome == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Running) &&
                        checkpoint?.Sent is [var earlier] && FoundationSelfSend.AuthoredRevision(earlier) == 1 &&
                        stored is { Revision: 2 },
                        "flush promotes the pending timer under its original authored revision and the checkpoint's first durable revision " +
                        $"({outcome}; latest checkpoint {checkpoint?.Instance} sent [{Revisions(checkpoint)}]; " +
                        $"own checkpoint {own?.Instance} sent [{Revisions(own)}]; birth first revision {birthFirst}; root revision {stored?.Revision})");
                    return queued.Reference;
                }

                async Task<Contract.ActorRef> QualifyParkAsync()
                {
                    unwrittenRevision = 0;
                    var queued = QueueExpected("park-after-volatile-work", parkWorkflow, 2);
                    await WaitUnwrittenAsync(1);
                    Check(await physical.ReadFirstRootAsync(scope.Tenant, queued.Reference.Id, token) is null,
                        "the exact pre-failure Native state has not been written");
                    await WaitForAsync(queued.Outcome);
                    var disposition = await queued.Outcome;
                    var parked = await physical.ReadFirstRootAsync(scope.Tenant, queued.Reference.Id, token);
                    Check(disposition == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Faulted) &&
                        parked is { Status: InstanceStatus.Faulted, Revision: 2, ParkAt: > 0, TerminalAt: null } &&
                        await physical.ReadRootActorAsync(scope.Tenant, queued.Reference.Id, token) is { Item.ParkRevision: 2 },
                        $"the first physical checkpoint is the selected Park ({disposition}, row status {parked?.Status})");
                    var actor = parked!.Actor.Id;
                    await using var db = Open();
                    var kept = await db.Database.SqlQuery<bool>($"""
                        SELECT (SELECT count(*) = 1 FROM "elsa_engine_message" WHERE "Target" = {actor})
                            AND EXISTS (SELECT 1 FROM "elsa_engine_message" WHERE "Target" = {actor} AND "Done"
                                AND "InboxScope" = {EfStore.RootSelfScope} AND "KeptBy" = {(short)ParkKeepReason.Arrived})
                            AND EXISTS (SELECT 1 FROM "elsa_engine_root" WHERE "Reference" = {queued.Reference.Id} AND "FirstRevision" = 2)
                            AND (SELECT count(*) = 1 FROM "elsa_engine_journal" WHERE "Actor" = {actor} AND "Revision" = 2) AS "Value"
                        """).SingleAsync(token);
                    Check(kept && await physical.ReadRootSequencedJournalAsync(scope.Tenant, queued.Reference.Id, 0, null, 64, token) is
                            { CapturedFromStart: true } history && history.Items.All(entry => entry.Revision == 2) &&
                        trace.ToString().Split("before inline Park", StringSplitOptions.None).Length == 2,
                        "Park keeps the exact failed local timer and committed history without a replay creator or pseudo revision");
                    return queued.Reference;
                }

                async Task<(Contract.ActorRef Reference, string Actor, string[] Expected)> QualifyOrderedParkAsync()
                {
                    unwrittenRevision = 0;
                    var queued = QueueExpected("park-ordered-mailbox", orderedParkWorkflow, 2);
                    await WaitUnwrittenAsync(1);
                    await WaitForAsync(queued.Outcome);
                    var parked = await physical.ReadFirstRootAsync(scope.Tenant, queued.Reference.Id, token);
                    Check(await queued.Outcome == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Faulted) &&
                        parked is { Revision: 2, Status: InstanceStatus.Faulted, ParkAt: > 0 } && FailOrderedTurn.Entries == 1,
                        "several volatile inputs can open one protected Park at the last sealed checkpoint");
                    await using var db = Open();
                    var actor = parked!.Actor.Id;
                    var rows = await db.Messages.Where(row => row.Target == actor).OrderBy(row => row.Seq).AsNoTracking().ToArrayAsync(token);
                    Check(rows is [{ Done: true }, { Done: true }, { Done: false }] && rows.All(row => row.InboxScope == EfStore.RootSelfScope) &&
                        volatileCohorts[actor].SequenceEqual(rows.Take(2).Select(row => row.Id)),
                        "the first commit keeps the selected two occurrences and preserves the not-yet-due timer after them");
                    return (queued.Reference, actor, rows.Select(row => row.Id).ToArray());
                }

                async Task QualifyShortJobAsync()
                {
                    var queued = QueueExpected("short-job", shortJobWorkflow, 1);
                    await WaitForAsync(queued.Outcome);
                    Check(await queued.Outcome == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Running) &&
                        await physical.ReadFirstRootAsync(scope.Tenant, queued.Reference.Id, token) is { Revision: 1, Jobs: not null },
                        "a job with a short timeout commits with its run, because any host may run it");
                    await using (CheckJobWorkers.Run(physical, owner, ownerAdapter, scope.Tenant, actor))
                        await WaitForFinishAsync(owner, physical, queued.Reference.Id);
                    ControlledJob.Attempts.Clear();
                    Check(await physical.ReadFirstRootAsync(scope.Tenant, queued.Reference.Id, token) is { Status: InstanceStatus.Finished, TerminalAt: { } ended } &&
                        await physical.ReadRootTerminalOutputAsync(scope.Tenant, queued.Reference.Id, ended, true, token) is { Values: not null } output &&
                        System.Text.Encoding.UTF8.GetString(output.Values).Contains("timeout", StringComparison.OrdinalIgnoreCase),
                        "its workflow handles the timeout");
                }

                async Task RecoverParkAsync(Worker successor, EfStore backend, Contract.ActorRef parked)
                {
                    FailAfterLocalTimer.Allow = true;
                    await AdmitRecoveryAsync(successor, backend, parked, "recover-inline-park");
                    EfStore.RootImage? current;
                    do
                    {
                        await successor.RunAsync(token);
                        await Task.Delay(5, token);
                        current = await backend.ReadFirstRootAsync(scope.Tenant, parked.Id, token);
                    } while (current?.Status != InstanceStatus.Finished);
                    Check(current is { ParkAt: null, Revision: >= 4 } && FailAfterLocalTimer.Entries == 2 &&
                        trace.ToString().Split("before inline Park", StringSplitOptions.None).Length == 2 &&
                        trace.ToString().Split("after inline Park", StringSplitOptions.None).Length == 2,
                        "cold Recover retries the one failed timer and never replays the earlier Native work");
                }

                async Task RecoverInitialParkAsync(Worker successor, EfStore backend, Contract.ActorRef parked)
                {
                    var initial = await backend.ReadFirstRootAsync(scope.Tenant, parked.Id, token) ??
                        throw new InvalidOperationException("The initial Park is missing.");
                    var key = FoundationInlineRetry.Key(backend.RootSelfIssuer!, initial.Actor.Id);
                    await using var db = Open();
                    var content = await db.Messages.AsNoTracking().SingleAsync(row => row.Target == initial.Actor.Id &&
                        row.InboxScope == EfStore.RootSelfScope && row.Id == key.Id, token);
                    var wrong = content.Payload!.Replace("original initial input", "different initial input", StringComparison.Ordinal);
                    Check(wrong != content.Payload && await ChangeRetryAsync(content.Payload, wrong) == 1,
                        "the fixture changes only the retained retry body behind its original identity");
                    await AdmitRecoveryAsync(successor, backend, parked, "recover-initial-wrong-body");
                    EfStore.RootImage? current;
                    do
                    {
                        await successor.RunAsync(token);
                        await Task.Delay(5, token);
                        current = await backend.ReadFirstRootAsync(scope.Tenant, parked.Id, token);
                    } while (current?.Revision < 2);
                    Check(current is { Revision: 2, Status: InstanceStatus.Faulted, ParkAt: > 0, State: null } && FailInitialTurn.Entries == 1 &&
                        await backend.ReadRootActorAsync(scope.Tenant, parked.Id, token) is { Item.ParkRevision: 1 } &&
                        await ChangeRetryAsync(wrong, content.Payload) == 1,
                        "the changed initial body refuses Recover without entering the model or changing its Park mark");

                    const string arrival = "arrival-during-initial-park";
                    var resume = Durable.Json.Write(new ResumeStimulus("while-parked"));
                    var window = TimeSpan.FromHours(1);
                    var admitted = postgres
                        ? await new PostgresRootAdmission(Open, window).AdmitDirectAsync(scope.Tenant, parked.Id,
                            arrival, NativeKinds.Resume, resume, cancellationToken: token) == true
                        : (await new SqliteRootAdmission(Open, window).SendAsync(scope.Tenant, parked,
                            arrival, NativeKinds.Resume, resume, null, null, token)).Outcome == Contract.AdmissionOutcome.Accepted;
                    Check(admitted, "an ordinary arrival is admitted while the initial retry is parked");
                    await successor.WokenAsync(new InstanceRef(initial.Actor.Id), token);

                    while (!await db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS (SELECT 1 FROM "elsa_engine_message" WHERE "Target" = {initial.Actor.Id} AND "Kind" = {NativeKinds.Resume}
                            AND "Done" AND "KeptBy" = {(short)ParkKeepReason.Arrived}) AS "Value"
                        """).SingleAsync(token))
                    {
                        await successor.RunAsync(token);
                        await Task.Delay(5, token);
                    }
                    var beforeRetry = (await backend.ReadFirstRootAsync(scope.Tenant, parked.Id, token))!;
                    var retryRevision = beforeRetry.Revision + 2;

                    await AdmitRecoveryAsync(successor, backend, parked, "recover-initial-still-failing");
                    do
                    {
                        await successor.RunAsync(token);
                        await Task.Delay(5, token);
                        current = await backend.ReadFirstRootAsync(scope.Tenant, parked.Id, token);
                    } while (current is not { Status: InstanceStatus.Faulted } || current.Revision < retryRevision);
                    Check(current is { ParkAt: > 0, State: null } && current.Revision == retryRevision && FailInitialTurn.Entries == 2 &&
                        await db.Database.SqlQuery<bool>($"""
                            SELECT EXISTS (SELECT 1 FROM "elsa_engine_message" WHERE "Target" = {initial.Actor.Id} AND "Id" = {key.Id}
                                AND "InboxScope" = {EfStore.RootSelfScope} AND "Done"
                                AND "KeptBy" = {(short)ParkKeepReason.Arrived}) AS "Value"
                            """).SingleAsync(token),
                        "the retry faults alone and preserves its original signed input beside the released arrival");

                    FailInitialTurn.Allow = true;
                    await AdmitRecoveryAsync(successor, backend, parked, "recover-initial-ready");
                    for (var attempt = 0; attempt < 150 && current?.Status != InstanceStatus.Finished; attempt++)
                    {
                        await successor.WokenAsync(new InstanceRef(initial.Actor.Id), token);
                        await successor.RunAsync(token);
                        await Task.Delay(5, token);
                        current = await backend.ReadFirstRootAsync(scope.Tenant, parked.Id, token);
                    }
                    if (current?.Status != InstanceStatus.Finished)
                    {
                        var entries = await db.Journal.AsNoTracking().Where(row => row.Actor == initial.Actor.Id)
                            .OrderByDescending(row => row.Revision).Take(4).Select(row => row.Entries).ToArrayAsync(token);
                        var inbox = await db.Database.SqlQuery<string>($"""
                            SELECT "Kind" || ':' || "InboxScope" || ':' || "Done" || ':' ||
                                coalesce(CAST("KeptBy" AS text), '') || ':' ||
                                "Seen" || ':' || "Attempts" AS "Value"
                            FROM "elsa_engine_message" WHERE "Target" = {initial.Actor.Id} ORDER BY "Seq"
                            """).ToArrayAsync(token);
                        throw new InvalidOperationException($"The combined retry has status {current?.Status}, revision {current?.Revision}, " +
                            $"owned {successor.Owns}. Recent journal entries: {string.Join(" | ", entries)}. Inbox: {string.Join(" | ", inbox)}");
                    }
                    Check(current is { ParkAt: null, TerminalAt: { } ended } && current.Revision >= retryRevision + 2 && FailInitialTurn.Entries == 3 &&
                        await backend.ReadRootTerminalOutputAsync(scope.Tenant, parked.Id, ended, true, token) is { Values: not null } output &&
                        System.Text.Encoding.UTF8.GetString(output.Values).Contains("original initial input", StringComparison.Ordinal),
                        $"cold Recover re-enters the original uncommitted start with the exact input and same actor identity " +
                        $"(revision {current?.Revision}, status {current?.Status}, entries {FailInitialTurn.Entries}, fault {current?.Fault})");

                    Task<int> ChangeRetryAsync(string? expected, string? replacement) => db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE "elsa_engine_message" SET "Payload" = {replacement} WHERE "Target" = {initial.Actor.Id}
                            AND "InboxScope" = {EfStore.RootSelfScope} AND "Id" = {key.Id} AND "Payload" = {expected}
                        """, token);
                }

                async Task AdmitRecoveryAsync(Worker successor, EfStore backend, Contract.ActorRef parked, string operation)
                {
                    var (projected, _) = await backend.ReadRootActorAsync(scope.Tenant, parked.Id, token) ??
                        throw new InvalidOperationException("The committed Park is missing.");
                    var window = TimeSpan.FromHours(1);
                    var pg = postgres ? new PostgresRootAdmission(Open, window) : null;
                    await using var db = Open();
                    var cursor = pg is not null ? await pg.OpenJournalCursorAsync(token) : await SqliteRootAdmission.ReadSelectionCursorAsync(db, token);
                    var selection = RootSelection.SealPark(cursor, scope.Tenant, parked.Id, projected.ParkRevision!.Value, projected.ParkAt!.Value);
                    var admitted = pg is not null
                        ? await pg.AdmitRootOperatorAsync(scope.Tenant, parked.Id, operation, Kinds.Recover, null, null, token, selection) is not null
                        : (await new SqliteRootAdmission(Open, window).OperateAsync(scope.Tenant, parked, operation,
                            Kinds.Recover, selection, null, null, token)).Outcome == Contract.AdmissionOutcome.Accepted;
                    Check(admitted, "the cold store accepts Recover for the exact Park selection");
                    var physicalActor = await backend.ReadFirstRootAsync(scope.Tenant, parked.Id, token);
                    await successor.WokenAsync(new InstanceRef(physicalActor!.Actor.Id), token);
                }

                async Task WaitForFinishAsync(Worker selected, EfStore backend, string reference)
                {
                    while (await backend.ReadFirstRootAsync(scope.Tenant, reference, token) is { Status: InstanceStatus.Running })
                    {
                        await selected.RunAsync(token);
                        await Task.Delay(5, token);
                    }
                }

                async ValueTask<ChildBirthProtectionOutcome> ProtectChildrenAsync(IReadOnlyList<PendingChildBirth> births, CancellationToken ct)
                {
                    if (births is not [var child] || FoundationChildIssuance.Verify(key, scope.Tenant, child.Actor, child.Issuance) is not
                        { ParentRevision: 2 } issue)
                        throw new InvalidOperationException("The inline owner issued an unexpected child.");
                    var parentReference = FoundationRootCreator.ReferenceFor(key, scope.Tenant, new(issue.Parent, 1));
                    if (offered is not { } offer || offer.Actor.Id != parentReference ||
                        child.Type != childStart.Type || child.TypeData != childStart.TypeData)
                        throw new InvalidOperationException("The child material did not follow its exact parent protection.");
                    await using var db = Open();
                    db.Database.SetCommandTimeout(1);
                    await using var write = await db.Database.BeginTransactionAsync(ct);
                    if (postgres) await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '1s'", ct);
                    Check(await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE "elsa_engine_partition" SET "Position" = "Position" WHERE "Id" = {issue.Fence().Partition}
                        """, ct) == 1 && !await HasChildBirthAsync(child.Actor, ct) &&
                        await db.Database.SqlQuery<bool>($"""
                            SELECT EXISTS (SELECT 1 FROM "elsa_engine_prepared_start"
                                WHERE "Reference" = {parentReference} AND "FirstRevision" = 2)
                                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_root" WHERE "Reference" = {parentReference}) AS "Value"
                            """).SingleAsync(ct),
                        "the child protector can lock the owner partition and sees only the exact parent preparation");
                    await write.RollbackAsync(ct);
                    if (childOffers.TryGetValue(parentReference, out var prior))
                    {
                        Check(prior.Offer == child && prior.RootIssuance == offer.Issuance,
                            "a transient child protection retry keeps the same parent and child issuances");
                        childOffers[parentReference] = prior with { Attempts = prior.Attempts + 1 };
                        return ChildBirthProtectionOutcome.Protected;
                    }
                    childOffers.Add(parentReference, (child, offer.Issuance, issue.Child, 1));
                    return parentReference == refusedParent ? ChildBirthProtectionOutcome.Refused : ChildBirthProtectionOutcome.Retry;
                }

                async Task<bool> HasChildBirthAsync(Contract.ActorRef child, CancellationToken ct)
                {
                    await using var db = Open();
                    return await db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS (SELECT 1 FROM "elsa_engine_root" WHERE "Tenant" = {scope.Tenant}
                            AND "Reference" = {child.Id}) AS "Value"
                        """).SingleAsync(ct);
                }

                Task<InlineStartOutcome> StartAsync(string operation, Workflow selected, string? input = null)
                {
                    var start = WorkflowActorType.Start(NativeExecutionModel.Start(selected, Modes.Ephemeral));
                    return requests.StartAsync(operation, input is null ? start : start with { Input = input },
                        model.CaptureInlineMaterial(selected), token).AsTask();
                }

                async Task QualifyPressureAsync()
                {
                    checkingPressure = true;
                    await SetBacklogAsync(pressure.Backlog.HighWater + 1);
                    var before = await CountDurableRowsAsync();
                    using (pressure.Begin(scope.Tenant, RootAdmissionKind.Input))
                    {
                        var admitted = StartAsync("volatile-through-pressure", pure);
                        await WaitForAsync(admitted);
                        Check(await admitted is { Disposition: InlineStartDisposition.Volatile, Actor: null, Status: Contract.ActorStatus.Finished } &&
                            await CountDurableRowsAsync() == before && protectionCalls == 0,
                            "the bound inline edge finishes write-free despite a full physical pressure list and occupied ordinary capacity");
                    }
                    const string preferred = "preferred-first-fence";
                    var prefersZero = InstanceRef.Spread(preferred, 2) == 0 ? preferred : preferred + "1";
                    Check(RootAdmissionPressure.PlaceInlineStart(prefersZero, [0, 1], pressure) == 1,
                        "placement prefers an under-water owned partition ahead of a full one");
                    Check(await StartAsync("rate-limited-before-turn", pure) is
                            { Disposition: InlineStartDisposition.Unavailable, RefusalReason: Contract.RefusalReason.RateLimited, RetryAfter: { } retry }
                            && retry > TimeSpan.Zero && owner.QueuedInlineRootCount == 0 && await CountDurableRowsAsync() == before &&
                            trace.ToString().Split("pure work", StringSplitOptions.None).Length == 2,
                        "the same bound tenant gets a definite rate refusal and retry interval before queueing any work");
                    await SetBacklogAsync(0);
                    var durable = WorkflowActorType.Start(NativeExecutionModel.Start(pure));
                    var durableStart = new StartSpec(durable.Type, durable.TypeData, durable.Input);
                    try
                    {
                        if (postgres)
                            await new PostgresRootAdmission(Open, TimeSpan.FromHours(1), pressure: pressure)
                                .StartProtectedAsync(new(scope.Tenant, "same-tenant-durable", durableStart),
                                    (_, _) => ValueTask.FromResult(true), token, token);
                        else
                            await new SqliteRootAdmission(Open, TimeSpan.FromHours(1), pressure)
                                .StartAsync(scope.Tenant, "same-tenant-durable", durableStart, null, null, token);
                        throw new InvalidOperationException("The inline and durable starts did not share their tenant rate bucket.");
                    }
                    catch (RootAdmissionRefused refusal) when (refusal.Admission.Reason == Contract.RefusalReason.RateLimited)
                    {
                        Check(await CountDurableRowsAsync() == before, "the ordinary provider admission sees the same consumed tenant start permit");
                    }

                    rateClock.Advance(TimeSpan.FromSeconds(10));
                    await SetBacklogAsync(pressure.Backlog.HighWater + 1);
                    var refused = StartAsync("promotion-refused-by-backlog", shortWait);
                    await WaitForAsync(refused);
                    Check(await refused is { Disposition: InlineStartDisposition.Refused, Actor: null,
                            RefusalReason: Contract.RefusalReason.InboxFull, RetryAfter: null } &&
                        await CountDurableRowsAsync() == before && protectionCalls == 0,
                        "a needed promotion checks the exact partition before protection and refuses without a replay hint");

                    rateClock.Advance(TimeSpan.FromSeconds(10));
                    await SetBacklogAsync(0);
                    var promoted = StartAsync("promotion-spends-one-permit", shortWait);
                    await WaitForAsync(promoted);
                    Check(await promoted is { Disposition: InlineStartDisposition.Committed, Actor: { } reference } &&
                        await physical.ReadFirstRootAsync(scope.Tenant, reference.Id, token) is { Status: InstanceStatus.Running } &&
                        protectionCalls == 1 && await StartAsync("post-promotion-rate-limit", pure) is
                            { Disposition: InlineStartDisposition.Unavailable, RefusalReason: Contract.RefusalReason.RateLimited },
                        "relief admits the fenced promotion with exactly one tenant permit");

                    rateClock.Advance(TimeSpan.FromSeconds(10));
                    var firstLarge = StartAsync("maximum-inline-input-1", pure, QualifiedInlineRootCoreChecks.MaximumInput());
                    rateClock.Advance(TimeSpan.FromSeconds(10));
                    var secondLarge = StartAsync("maximum-inline-input-2", pure, QualifiedInlineRootCoreChecks.MaximumInput());
                    rateClock.Advance(TimeSpan.FromSeconds(10));
                    var durableBeforeLimit = await CountDurableRowsAsync();
                    Check(!firstLarge.IsCompleted && !secondLarge.IsCompleted && owner.QueuedInlineRootCount == 2 &&
                        await StartAsync("over-owner-byte-budget", pure, QualifiedInlineRootCoreChecks.MaximumInput()) is
                            { Disposition: InlineStartDisposition.Unavailable, RefusalReason: null },
                        "maximum legal ASCII starts fit individually but their UTF-16 captures exhaust the owner budget before the count limit");
                    var small = StartAsync("small-after-byte-refusal", pure);
                    Check(!small.IsCompleted && owner.QueuedInlineRootCount == 3 && await CountDurableRowsAsync() == durableBeforeLimit &&
                        await StartAsync("rate-after-small", pure) is { RefusalReason: Contract.RefusalReason.RateLimited },
                        "a byte refusal refunds its reservation, and the same tenant can spend it on a small start without provider writes");
                    await owner.ReleaseAsync(token);
                    Check(await firstLarge is { Disposition: InlineStartDisposition.Unknown } &&
                        await secondLarge is { Disposition: InlineStartDisposition.Unknown } &&
                        await small is { Disposition: InlineStartDisposition.Unknown } &&
                        await owner.GainAsync(0, token),
                        "stand-down releases every queued capture and settles the original callers after ownership loss");
                    rateClock.Advance(TimeSpan.FromSeconds(10));
                    var largeAfterReset = StartAsync("maximum-after-reset", pure, QualifiedInlineRootCoreChecks.MaximumInput());
                    await WaitForAsync(largeAfterReset);
                    Check(await largeAfterReset is { Disposition: InlineStartDisposition.Volatile } && protectionCalls == 1,
                        "the next owner interval admits a maximum input and completes it without invoking durable protection");
                    checkingPressure = false;

                    async Task SetBacklogAsync(int depth)
                    {
                        await using var db = Open();
                        await db.Partitions.Where(partition => partition.Id == 0)
                            .ExecuteUpdateAsync(update => update.SetProperty(partition => partition.Backlog, depth), token);
                        await physical.PrimeAdmissionPressureAsync(token);
                    }

                    async Task<long> CountDurableRowsAsync()
                    {
                        await using var db = Open();
                        return await db.Database.SqlQueryRaw<long>("""
                            SELECT (SELECT count(*) FROM "elsa_engine_prepared_start") + (SELECT count(*) FROM "elsa_engine_start_receipt") +
                                (SELECT count(*) FROM "elsa_engine_root") + (SELECT count(*) FROM "elsa_engine_actor") +
                                (SELECT count(*) FROM "elsa_engine_message") + (SELECT count(*) FROM "elsa_engine_journal") AS "Value"
                            """).SingleAsync(token);
                    }
                }

                async Task WaitForAsync(Task receipt)
                {
                    while (!receipt.IsCompleted)
                    {
                        token.ThrowIfCancellationRequested();
                        await owner.RunAsync(token);
                        await BeatAsync();
                        if (!receipt.IsCompleted) await Task.Delay(5, token);
                    }
                }

                bool ProtectorOffered(string reference)
                {
                    lock (protectorOffers) return protectorOffers.Contains(reference);
                }

                async Task BeatAsync()
                {
                    if (Environment.TickCount64 - lastBeat < lease.TotalMilliseconds / 3) return;
                    lastBeat = Environment.TickCount64;
                    await ownerBeat.BeatAsync(token);
                }

                async Task WaitUnwrittenAsync(long revision)
                {
                    while (unwrittenRevision < revision)
                    {
                        token.ThrowIfCancellationRequested();
                        await owner.RunAsync(token);
                        await BeatAsync();
                        if (unwrittenRevision < revision) await Task.Delay(5, token);
                    }
                }

                async ValueTask<bool> CreateCanReadPreparationAsync(PendingRootStart offer, string exactActor, CancellationToken ct)
                {
                    await using var db = Open();
                    return await db.Database.SqlQuery<int>($"""
                        SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_prepared_start"
                        WHERE "Reference" = {offer.Actor.Id}
                        """).SingleAsync(ct) == 1 && !await db.Messages.AnyAsync(message => message.Target == exactActor, ct) &&
                        await store.ReadFirstRootAsync(scope.Tenant, offer.Actor.Id, ct) is null;
                }
            }

            (Message Creator, TurnCommit Turn) Sealed(string operation, long revision)
            {
                var address = InstanceRef.In(0, scope.Tenant + "_" + Guid.NewGuid().ToString("N"));
                var reference = FoundationRootCreator.ReferenceFor(key, scope.Tenant, new(address.Id, 1));
                var storedOperation = PreparedStartRules.InlineOperation(operation);
                var creator = FoundationRootCreator.Create(address, storedOperation, FoundationRootCreator.OperationDigest(storedOperation),
                    new StartSpec("workflow", "sealed", Ephemeral: true) { FoundationInlineTenant = scope.Tenant }, null, null)
                    with { FoundationRootBinding = (address.Id, scope.Tenant, reference) };
                var header = new FoundationHeaderChange("selected-model", new Dictionary<string, string> { ["definition"] = "sealed" });
                var row = new InstanceRow(address.Id, "workflow", "sealed", InstanceStatus.Running, """{"wait":true}""", revision,
                    Parent: null, StateVersion: 1, Creation: 1,
                    StartIntent: CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload))
                {
                    FoundationInlineBirth = (scope.Tenant, creator.InboxKey),
                    FoundationDispatchHeader = new(scope.Tenant, reference, header),
                    NextJobGeneration = 0
                };
                var wait = new SubscriptionRow(scope.Tenant + "_event", address.Id, "resume", Creation: 1) { Tenant = scope.Tenant };
                return (creator, new(address.Id, row, null, [], [], [], [wait], [], """["start","waiting"]""")
                    { Header = header });
            }

            // The presence read of an executable: the PostgreSQL host's, or the shared read inside a SQLite transaction.
            async Task<bool?> PresentAsync(string executable)
            {
                if (postgres) return await Kernel.Foundation.Postgres.PostgresPreviewHosting.Proofs(Open, scope).HasLiveExecutableAsync(executable, token);
                await using var db = Open();
                await using var transaction = await db.Database.BeginTransactionAsync(token);
                return await PreparedStartStatements.For(db).HasLiveExecutableAsync(db, scope.Tenant, executable, token);
            }

            async Task<int> CountAsync(Message message, string table, string column, CancellationToken ct)
            {
                await using var db = Open();
                return await db.Database.SqlQueryRaw<int>($$"""
                    SELECT CAST(count(*) AS integer) AS "Value" FROM "{{table}}" WHERE "{{column}}" = {0}
                    """, message.Target.Id).SingleAsync(ct);
            }
        }
        finally { directory?.Delete(recursive: true); }
    }

    public sealed class FinishAcrossCutoff : Activity
    {
        internal static readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal static readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async ValueTask<Transition> ExecuteAsync(TestContext context)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(context.CancellationToken);
            return Complete();
        }
    }

    public sealed class CancelAcrossCutoff : Activity
    {
        internal static readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal static readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async ValueTask<Transition> ExecuteAsync(TestContext context)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(context.CancellationToken);
            return Cancel("The step cancelled its run.");
        }
    }

    public sealed class HoldAcrossCutoff : Activity
    {
        internal static TaskCompletionSource Entered { get; private set; } = new();
        internal static TaskCompletionSource Release { get; private set; } = new();

        internal static void Reset() => (Entered, Release) = (new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously));

        protected override async ValueTask<Transition> ExecuteAsync(TestContext context)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(context.CancellationToken);
            return Complete();
        }
    }

    public sealed class FaultNow : Activity
    {
        protected override ValueTask<Transition> ExecuteAsync(TestContext context) => new(Fault("inline.fault", "The step faulted its run."));
    }

    public sealed class CancelNow : Activity
    {
        protected override ValueTask<Transition> ExecuteAsync(TestContext context) => new(Cancel("The step cancelled its run."));
    }

    /// <summary>
    /// Ends the turn that reaches it with an error, by reporting what a host reports when it cannot evaluate for now. Any
    /// other error of a container only faults the step.
    /// </summary>
    public abstract class InterruptsTurn : Elsa.Activities.CompositeActivity
    {
        public override void OnChildCompleted(Elsa.Activities.CompositeContext context, Elsa.Activities.ChildCompleted child) =>
            throw new InvalidOperationException("This activity does not start any children.");
    }

    [Elsa.Activities.Activity("Tests.FailAfterLocalTimer"), Elsa.Activities.Version("1.0.0"), Elsa.Activities.ActivityOutcome("Done")]
    public sealed class FailAfterLocalTimer : InterruptsTurn
    {
        internal static bool Allow;
        internal static int Entries;

        public override void Execute(Elsa.Activities.CompositeContext context)
        {
            Interlocked.Increment(ref Entries);
            if (!Allow) throw new NativeExpressionsUnavailableException("The Native timer continuation could not execute.");
            context.Complete();
        }
    }

    [Elsa.Activities.Activity("Tests.FailInitialTurn"), Elsa.Activities.Version("1.0.0"), Elsa.Activities.ActivityOutcome("Done")]
    public sealed class FailInitialTurn : InterruptsTurn
    {
        internal static bool Allow;
        internal static int Entries;

        public override void Execute(Elsa.Activities.CompositeContext context)
        {
            Interlocked.Increment(ref Entries);
            if (!Allow) throw new NativeExpressionsUnavailableException("The Native first turn could not execute.");
            context.Complete();
        }
    }

    public sealed class ControlledJob : Activity<string>
    {
        internal static readonly ConcurrentQueue<(string Actor, TaskCompletionSource<string> Exit)> Attempts = new();
        protected override async ValueTask<Transition> ExecuteAsync(TestContext context)
        {
            var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Attempts.Enqueue((context.Instance.Id, gate));
            return Complete(await gate.Task.WaitAsync(context.CancellationToken));
        }
    }

    [Elsa.Activities.Activity("Tests.FailOrderedTurn"), Elsa.Activities.Version("1.0.0"), Elsa.Activities.ActivityOutcome("Done")]
    public sealed class FailOrderedTurn : InterruptsTurn
    {
        internal static bool Allow;
        internal static int Entries;

        public override void Execute(Elsa.Activities.CompositeContext context)
        {
            Interlocked.Increment(ref Entries);
            if (!Allow) throw new NativeExpressionsUnavailableException("The ordered Native cohort could not execute.");
            context.Complete();
        }
    }

    private static void Check(bool result, string description)
    {
        if (!result) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }
}
