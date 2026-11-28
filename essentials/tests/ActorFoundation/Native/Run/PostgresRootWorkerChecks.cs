using System.Data.Common;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Elsa.ActorFoundation.TestSupport;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Postgres;
using Kernel.Native.Preview;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Contract = Kernel.Foundation.Contracts;
using PublicActor = Kernel.WorkflowActor.WorkflowActor;

namespace Kernel.Native.Run;

/// <summary>Run birth and restart as separate processes against the same dedicated PostgreSQL database.</summary>
internal static class PostgresRootWorkerChecks
{
    // An ASCII value large enough to exercise the checkpoint envelope while leaving the
    // workflow's state framing and terminal header room to grow.
    private const int LargeApprovalLength = 16_410_000;

    internal static async Task<int> RunAtomicAdmissionAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var stop = limit.Token;
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Supply a fresh PostgreSQL preview database.");
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
        KernelDb Open() => PostgresPreviewHosting.CreateShippedContext(options, PublicActor.ActorType, protectsStarts: true);
        await using var db = Open();
        Require(await PostgresFixtureDatabase.IsEmptyAsync(db, stop), "Use an empty atomic admission database.");
        await PostgresPreviewHosting.InstallShippedAsync(options, PublicActor.ActorType, protectsStarts: true, publisherScope: null, stop);
        await db.Database.ExecuteSqlRawAsync("""CREATE TABLE "AtomicPinFixture" ("Actor" text PRIMARY KEY)""", stop);

        var admission = new PostgresRootAdmission(Open, TimeSpan.FromHours(1));
        var spec = PublicActor.Start(NativeExecutionModel.Start("atomic-admission", Modes.Balanced));
        var scope = ContractScopes.Bind("atomic");
        var offers = new ConcurrentDictionary<string, PendingRootStart>();
        var wakes = 0;
        var starts = new BoundProtectedRootStarts(PublicActor.ActorType, (operation, start, token, caller) =>
            admission.AdmitAtomicRootStartAsync(scope.Tenant, operation, start,
                (offer, write, ct, commit) => ProtectAsync(offer, write, operation == "rollback", ct, commit), token, caller,
                _ => Interlocked.Increment(ref wakes)));

        var aborted = await starts.StartAsync("rollback", spec, stop);
        Require(aborted.Outcome == Contract.AdmissionOutcome.Refused && wakes == 0, "A rolled back start cannot report acceptance or wake an owner.");
        Require(await RowsAsync() is { Pins: 0, Births: 0, Matching: 0 }, "The abort must roll back the pin and the actor birth.");
        var abortedOffer = offers.Values.Single();
        Require(await PostgresPreviewHosting.ConfirmPreparedStartAsync(Open, scope, abortedOffer.Actor, abortedOffer.Issuance, stop) ==
            RootStartProof.PreparationDisarmed, "The aborted signed birth must be provably absent.");

        var receipts = await Task.WhenAll(starts.StartAsync("retry", spec, stop).AsTask(), starts.StartAsync("retry", spec, stop).AsTask());
        Require(receipts.Count(r => r.Outcome == Contract.AdmissionOutcome.Accepted) == 1 &&
                receipts.Count(r => r.Outcome == Contract.AdmissionOutcome.Duplicate) == 1 &&
                receipts[0].Actor == receipts[1].Actor && wakes == 1, "Concurrent retries must keep the original actor and wake it once.");
        Require(await RowsAsync() is { Pins: 1, Births: 1, Matching: 1 }, "Only the winner can commit a pin, in the same transaction as its birth.");
        var acceptedOffer = offers[receipts[0].Actor!.Value.Id];
        Require(await PostgresPreviewHosting.HasAcceptedPreparedStartAsync(Open, scope, acceptedOffer.Actor, acceptedOffer.Issuance, stop) &&
            await PostgresPreviewHosting.ConfirmPreparedStartAsync(Open, scope, acceptedOffer.Actor, acceptedOffer.Issuance, stop) ==
                RootStartProof.Unresolved, "The existing proof must see the birth and keep its pin until retirement.");
        Console.WriteLine("A failure after both writes rolled both back. Concurrent retries returned one admission and one duplicate, with a single pin, birth and wake.");
        return 0;

        async ValueTask<bool> ProtectAsync(PendingRootStart offer, Func<DbTransaction, CancellationToken, ValueTask<bool>> write,
            bool abort, CancellationToken token, CancellationToken commit)
        {
            offers.TryAdd(offer.Actor.Id, offer);
            await using var pins = Open();
            await using var transaction = await pins.Database.BeginTransactionAsync(token);
            await pins.Database.ExecuteSqlInterpolatedAsync($"""INSERT INTO "AtomicPinFixture" VALUES ({offer.Actor.Id})""", token);
            if (!await write(transaction.GetDbTransaction(), token) || abort) return false;
            await transaction.CommitAsync(commit);
            return true;
        }

        Task<AtomicRows> RowsAsync() => db.Database.SqlQueryRaw<AtomicRows>("""
            SELECT (SELECT count(*) FROM "AtomicPinFixture") AS "Pins", (SELECT count(*) FROM "FoundationRootBirths") AS "Births",
                (SELECT count(*) FROM "AtomicPinFixture" p JOIN "FoundationRootBirths" b ON b."Reference" = p."Actor"
                    AND b.xmin = p.xmin) AS "Matching"
            """).SingleAsync(stop);

        static void Require(bool condition, string failure)
        {
            if (!condition) throw new InvalidOperationException(failure);
        }
    }

    private sealed record AtomicRows(long Pins, long Births, long Matching);

    internal static async Task<int> RunCreatorClaimsAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var stop = limit.Token;
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Supply a fresh PostgreSQL preview database.");
        var cut = new ClaimCommitCut();
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
        var observed = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).AddInterceptors(cut).Options;
        KernelDb Open() => PostgresPreviewHosting.CreateShippedContext(options, PublicActor.ActorType, protectsStarts: true);
        var store = new EfStore(() => PostgresPreviewHosting.CreateShippedContext(observed, PublicActor.ActorType, protectsStarts: true), postgres: true);
        await using var db = Open();
        Require(await PostgresFixtureDatabase.IsEmptyAsync(db, stop), "Use an empty creator claim database.");
        await store.CreateAsync(2);
        await store.InstallPreviewRootSchemaAsync(stop);
        await store.EnableRootSelfSendsAsync(stop);
        await store.EnableRootJobsAsync(stop);
        await store.EnableRootChildrenAsync(stop);
        var roots = store.BindWorkerNode();
        const string definition = "creator-claim";
        var registry = new WorkflowRegistry().Add(Wf.Workflow(definition, Wf.WriteLine("write", "creator claim ran")));
        var model = PostgresNativeRootOwner.Adapter(store, roots, registry);
        var ingress = new PostgresRootAdmission(Open, TimeSpan.FromHours(1));
        var spec = PublicActor.Start(NativeExecutionModel.Start(definition, Modes.Balanced));
        var actorSpec = new StartSpec(spec.Type, spec.TypeData, spec.Input);
        List<InstanceRef> turns = [];
        var settings = new WorkerOptions { Partitions = 2, PollWokenPartitions = true, OnTurn = (actor, _, _) => turns.Add(actor) };
        await using var owner = new Worker("claim-owner", 0, store, model, settings);
        await owner.GainSetAsync([0, 1], stop);
        await owner.WokenAsync(null, stop);
        await owner.RunAsync(stop);

        var first = await AdmitAsync("first");
        var fence = owner.Fences.Single(f => f.Partition == first.Partition);
        var reader = (IOwnerPollLookups)store;
        var (unclaimed, _) = await reader.PollLookupsAsync([fence with { Position = fence.Position + 1 }], TimeSpan.Zero,
            8, _ => [], stop, claimOwner: owner.Node);
        Require(unclaimed.Messages is [{ ClaimedEpoch: null }] && await SeenAsync(first) == 0,
            "A mismatched fence must return the ordinary unread creator without marking it.");
        var (staleExact, _) = await reader.PollLookupsAsync([fence with { Position = fence.Position + 1 }], TimeSpan.Zero,
            8, _ => [], stop, claimOwner: owner.Node, creators: [first]);
        Require(staleExact.Messages.Count == 0 && await SeenAsync(first) == 0,
            "An exact wake cannot deliver a creator under a stale fence.");

        var firstCommitObserved = false;
        cut.AfterCommit = async () =>
        {
            Require(turns.Count == 0 && await SeenAsync(first) == fence.Epoch,
                "The first seen mark is durable before the workflow enters its turn.");
            firstCommitObserved = true;
        };
        owner.WakeCommittedCreator(first);
        await owner.RunAsync(stop);
        Require(firstCommitObserved && turns.SequenceEqual([first]) && await CompletedAsync(first),
            "A successful exact claim runs and commits the first turn in the same pass.");

        var lost = await AdmitAsync("lost-ack");
        var oldEpoch = owner.EpochOf(lost.Partition);
        var lostAck = false;
        cut.AfterCommit = async () =>
        {
            Require(await SeenAsync(lost) == oldEpoch, "The injected acknowledgement loss follows a real PostgreSQL commit.");
            lostAck = true;
            throw new IOException("fixture lost the poll claim acknowledgement");
        };
        owner.WakeCommittedCreator(lost);
        await owner.RunAsync(stop);
        Require(lostAck && turns.SequenceEqual([first]) && owner.EpochOf(lost.Partition) > oldEpoch,
            "An unknown claim enters no model turn and recovery takes a fresh fence.");
        await FinishAsync(owner, lost);

        var transferred = await AdmitAsync("owner-loss");
        fence = owner.Fences.Single(f => f.Partition == transferred.Partition);
        var (claimed, _) = await reader.PollLookupsAsync([fence], TimeSpan.Zero, 8, _ => [], stop,
            claimOwner: owner.Node, creators: [transferred]);
        Require(claimed.Messages is [var delivery] && delivery.ClaimedEpoch == fence.Epoch, "The old owner claimed the creator.");
        await owner.DisposeAsync();
        await using var successor = new Worker("claim-successor", 0, store, model, settings);
        await successor.GainSetAsync([0, 1], stop);
        await successor.WokenAsync(null, stop); // runtime activation requests the initial full poll
        await FinishAsync(successor, transferred);
        Require(turns.SequenceEqual([first, lost, transferred]), "Each admitted workflow entered exactly one turn.");
        Console.WriteLine("A stale fence refused the claim. Acknowledged claims run after commit. Lost acknowledgement and owner transfer recovered once without another hint.");
        return 0;

        async Task<InstanceRef> AdmitAsync(string operation)
        {
            var receipt = await ingress.AdmitAsync("claims", operation, actorSpec, cancellationToken: stop);
            var replay = await ingress.AdmitAsync("claims", operation, actorSpec, cancellationToken: stop);
            Require(replay.Duplicate && replay.Reference == receipt.Reference, "A replay must keep the original admission.");
            var root = await ingress.ResolveAsync("claims", receipt.Reference, stop) ?? throw new InvalidOperationException("Missing birth.");
            return new(root.Id);
        }

        Task<long> SeenAsync(InstanceRef actor) => db.Messages.AsNoTracking().Where(row => row.Id == "root:" + actor.Id)
            .Select(row => row.Seen).SingleAsync(stop);

        Task<bool> CompletedAsync(InstanceRef actor) => db.Instances.AsNoTracking().AnyAsync(row =>
            row.Id == actor.Id && row.Status == InstanceStatus.Finished && row.Revision == 1, stop);

        async Task FinishAsync(Worker worker, InstanceRef actor)
        {
            for (var pass = 0; pass < 6 && !await CompletedAsync(actor); pass++) await worker.RunAsync(stop);
            Require(await CompletedAsync(actor), "A committed creator must still finish under a fresh fence.");
            Require((await store.ReadJournalOfAsync(actor.Partition, actor.Id, 0, stop)).Count == 1,
                "Recovery must produce one committed journal revision.");
        }

        static void Require(bool condition, string failure)
        {
            if (!condition) throw new InvalidOperationException(failure);
        }
    }

    private sealed class ClaimCommitCut : DbTransactionInterceptor
    {
        internal Func<Task>? AfterCommit;

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) =>
            Interlocked.Exchange(ref AfterCommit, null)?.Invoke() ?? Task.CompletedTask;
    }

    internal static async Task<int> RunCreatorMarksAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var stop = limit.Token;
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Supply a fresh PostgreSQL preview database.");
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
        KernelDb Open() => PostgresPreviewHosting.CreateShippedContext(options, PublicActor.ActorType, protectsStarts: true);
        await using var db = Open();
        if (!await PostgresFixtureDatabase.IsEmptyAsync(db, stop))
            throw new InvalidOperationException("Creator marks require an empty fixture database.");
        var store = new EfStore(Open, postgres: true);
        await store.CreateAsync(1);
        await store.InstallPreviewRootSchemaAsync(stop);
        await store.EnableRootSelfSendsAsync(stop);
        await store.EnableRootJobsAsync(stop);
        await store.EnableRootChildrenAsync(stop);
        store.BindWorkerNode();
        var ingress = new PostgresRootAdmission(Open, TimeSpan.FromHours(1));
        var spec = PublicActor.Start(NativeExecutionModel.Start(DirectApprovalWorkflow.Definition, Modes.Balanced));
        var lease = TimeSpan.FromSeconds(30);
        var (first, second) = (await AdmitAsync("first"), await AdmitAsync("second"));
        var fence = (await store.TakeAsync([0], "creator-marks", lease, stop)).Taken.Single();
        var batch = CommitBatch.Owned([fence], lease, false, [], [first, second], []);

        await db.Messages.Where(row => row.Id == second.Id).ExecuteUpdateAsync(change => change.SetProperty(row => row.Done, true), stop);
        if ((await store.CommitAsync(batch, stop)).Landed ||
            await db.Messages.Where(row => row.Id == first.Id).Select(row => row.Seen).SingleAsync(stop) != 0)
            throw new InvalidOperationException("A missing eligible creator must roll back the other creator's mark.");
        await db.Messages.Where(row => row.Id == second.Id).ExecuteUpdateAsync(change => change.SetProperty(row => row.Done, false), stop);
        if (!(await store.CommitAsync(batch, stop)).Landed ||
            await db.Messages.CountAsync(row => (row.Id == first.Id || row.Id == second.Id) && row.Seen == fence.Epoch && row.Trial == 0, stop) != 2)
            throw new InvalidOperationException("Both creators must be marked under the same fence without changing Trial.");
        Console.WriteLine("Creator Seen writes batch atomically; a missing eligible row rolls back the other mark.");
        return 0;

        async Task<InboxKey> AdmitAsync(string operation)
        {
            var receipt = await ingress.AdmitAsync("marks", operation, new(spec.Type, spec.TypeData, spec.Input), cancellationToken: stop);
            var root = await ingress.ResolveAsync("marks", receipt.Reference, stop) ?? throw new InvalidOperationException("Missing birth.");
            return new InboxKey("root:" + root.Id);
        }
    }

    internal static async Task<int> RunAsync(string phase, string? reference, string mode = Modes.Balanced)
    {
        const string tenant = "preview";
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ??
            throw new InvalidOperationException("Set KERNEL_PREVIEW_POSTGRES to the dedicated preview database.");
        var sql = new Counting();
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).AddInterceptors(sql, sql.Transactions).Options;
        KernelDb Open() => new(options);
        var store = new EfStore(Open, postgres: true);
        var probeOptions = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
        var probe = new EfStore(() => new KernelDb(probeOptions), postgres: true);
        var ingress = new PostgresRootAdmission(Open, TimeSpan.FromHours(1));
        var registry = new WorkflowRegistry().Add(DirectApprovalWorkflow.Build());

        var birth = phase is "birth" or "budget-birth";
        var budget = phase is "budget-birth" or "budget-restart";
        if (birth)
        {
            await store.CreateAsync(1);
            await ingress.InstallAsync();
            var spec = PublicActor.Start(NativeExecutionModel.Start(DirectApprovalWorkflow.Definition, mode));
            var admission = await ingress.AdmitAsync(tenant, Guid.NewGuid().ToString("N"), new(spec.Type, spec.TypeData, spec.Input));
            reference = admission.Reference;
        }
        if (reference is null || phase is not ("birth" or "restart" or "bounds" or "budget-birth" or "budget-restart")) throw new ArgumentException("Supply the birth or restart phase and its reference.");
        await using var owner = await PostgresNativeRootOwner.ActivateAsync(store, $"preview-{Environment.ProcessId}", tenant, reference, registry);
        Console.WriteLine($"owner {Environment.ProcessId}");
        if (birth)
        {
            var started = await Drive(1, "birth");
            var frame = Json.Read<NativeState>(started.State!).Frames.Single().Key;
            var approval = budget ? new string('x', LargeApprovalLength) : "Ada";
            if (!await Accept("approval-1", approval, frame)) throw new InvalidOperationException("First approval was declined.");
            var checkpoint = await Drive(2, "first approval");
            var state = Json.Read<NativeState>(checkpoint.State!);
            if (checkpoint.Status != InstanceStatus.Running || state.Mode != mode ||
                state.Frames[frame].State!.AsArray().Single()!.GetValue<string>() != approval) return 1;
            if (budget) await CheckBudget(checkpoint, 2);
            Console.WriteLine($"reference {reference}");
        }
        else
        {
            var before = await Read();
            if (before is not { Revision: 2, Status: InstanceStatus.Running }) return 1;
            var frame = Json.Read<NativeState>(before.State!).Frames.Single().Key;
            sql.Reset();
            if (await Accept("approval-1", "alternative", frame)) return 1;
            await owner.WokenAsync(null);
            await owner.RunAsync();
            Report("duplicate");
            var same = await Read();
            if (same.Revision != 2 || same.State != before.State) return 1;
            if (budget) await CheckBudget(same, 2);
            if (!await Accept("approval-2", "Grace", frame)) return 1;
            var unrelated = phase == "bounds" ? await CheckBoundaries(before) : null;
            var ended = await Drive(3, "final approval");
            if (unrelated is not null)
            {
                await using var db = Open();
                if (await db.Subscriptions.CountAsync(s => s.Instance == unrelated) != 1) return 1;
                await db.Subscriptions.Where(s => s.Instance == unrelated).ExecuteDeleteAsync();
                Console.WriteLine("terminal transition preserved an unrelated root's wait");
            }
            var approvals = Json.Read<NativeState>(ended.State!).Results["approve"]!.AsArray();
            if (ended is not { Status: InstanceStatus.Finished, TerminalRevision: 3, TerminalAt: not null } ||
                approvals.Count != 2 || approvals[1]!.GetValue<string>() != "Grace") return 1;
            var first = approvals[0]!.GetValue<string>();
            if (budget)
            {
                if (first.Length != LargeApprovalLength || first.AsSpan().IndexOfAnyExcept('x') >= 0) return 1;
                await CheckBudget(ended, 3);
            }
            else if (first != "Ada") return 1;
            Console.WriteLine(budget ? "completed the near-limit approval and Grace once" : "completed Ada, Grace once");
        }
        return 0;

        async Task CheckBudget(EfStore.RootImage image, long revision)
        {
            await using var db = new KernelDb(probeOptions);
            var physical = await db.Database.SqlQuery<StoredText>($"""
                SELECT octet_length("State") AS "StateBytes",
                    octet_length("FoundationHeader") AS "HeaderBytes",
                    octet_length("Id") + octet_length("FoundationReference") + octet_length("FoundationTenant")
                    + octet_length("Model") + octet_length("Definition")
                    + coalesce(octet_length("Parent"), 0) + coalesce(octet_length("Fault"), 0)
                    + coalesce(octet_length("Children"), 0) + coalesce(octet_length("Jobs"), 0)
                    + coalesce(octet_length("CustomHandles"), 0) AS "OtherBytes"
                FROM "Instances" WHERE "Id" = {image.Actor.Id} AND "FoundationReference" = {reference}
                    AND "FoundationTenant" = {tenant} AND "Revision" = {revision}
                """).SingleAsync();
            var journal = await probe.ReadJournalOfAsync(0, image.Actor.Id, 0);
            var bytes = physical.StateBytes + physical.HeaderBytes + physical.OtherBytes;
            var logicalStateBytes = Encoding.UTF8.GetByteCount(image.State!);
            var approvals = journal.SelectMany(entry => Json.Read<JsonElement[]>(entry.Entries))
                .Where(entry => entry.ValueKind == JsonValueKind.String)
                .Select(entry => entry.GetString())
                .Where(entry => entry?.StartsWith("approved:", StringComparison.Ordinal) is true);
            string[] expectedApprovals = revision == 2 ? ["approved:approval-1"] : ["approved:approval-1", "approved:approval-2"];
            if (physical.StateBytes <= logicalStateBytes || physical.HeaderBytes <= 0 ||
                bytes < LargeApprovalLength || bytes > 16_457_728 || !approvals.SequenceEqual(expectedApprovals) ||
                !journal.Select(entry => entry.Revision).SequenceEqual(Enumerable.Range(1, (int)revision).Select(value => (long)value)))
                throw new InvalidOperationException("The persisted checkpoint or journal missed the near-limit qualification.");
            Console.WriteLine($"revision {revision}: stored text {bytes}, state {physical.StateBytes}, framing {physical.StateBytes - logicalStateBytes}, header {physical.HeaderBytes}, journal revisions {journal.Count}");
        }

        async Task<string> CheckBoundaries(EfStore.RootImage current)
        {
            var worker = (Worker)owner;
            var fence = worker.Fences.Single();
            var input = (await ingress.ReadPendingDirectAsync(tenant, reference)).Single();
            var row = (await store.LoadAsync([current.Actor.Id])).Single() with { Revision = 3, Status = InstanceStatus.Finished };
            var supported = new TurnCommit(row.Id, row, 2, [], [input.InboxKey], [], [], [], """["end"]""", Unsubscribe: true);
            var baseline = new CommitBatch(fence.Partition, fence.Epoch, fence.Position, TimeSpan.FromSeconds(10), false, [supported], [], []);
            foreach (var extra in new[] { supported with { Sent = [new Message("unused", new(row.Id), "extra")] },
                supported with { FoundationPublicationSequence = 17 } })
            {
                try { await store.CommitAsync(baseline with { Turns = [extra] }); }
                catch (NotSupportedException) { continue; }
                throw new InvalidOperationException("A root checkpoint silently dropped an authored effect.");
            }

            await using var db = Open();
            var other = $"0/unrelated-{Guid.NewGuid():N}";
            db.Subscriptions.AddRange(new SubscriptionEntity { Key = "checks", Instance = row.Id, Wait = "open", Partition = fence.Partition },
                new SubscriptionEntity { Key = "checks", Instance = other, Wait = "open", Partition = fence.Partition });
            await db.SaveChangesAsync();
            if ((await store.CommitAsync(baseline)).Landed || (await Read()).Revision != 2 ||
                !(await ingress.ReadPendingDirectAsync(tenant, reference)).Select(m => m.InboxKey).SequenceEqual([input.InboxKey]) ||
                (await probe.ReadJournalOfAsync(fence.Partition, row.Id, 0)).Count != 2 ||
                await db.Partitions.Where(p => p.Id == fence.Partition).Select(p => p.Position).SingleAsync() != fence.Position ||
                await db.Subscriptions.CountAsync(s => s.Instance == row.Id || s.Instance == other) != 2)
                throw new InvalidOperationException("A terminal refusal changed the checkpoint, input, journal, position or waits.");
            await db.Subscriptions.Where(s => s.Instance == row.Id && s.Key == "checks" && s.Wait == "open").ExecuteDeleteAsync();
            Console.WriteLine("extra sends and publication effects refused; terminal guard rolled back all writes");
            return other;
        }

        async Task<bool> Accept(string id, string name, string frame) =>
            await ingress.AdmitDirectAsync(tenant, reference, id, CompositeSignal.Kind, Json.Write(new CompositeSignal(frame, "approve", name)))
                ?? throw new InvalidOperationException("Target unavailable.");

        async Task<EfStore.RootImage> Read() => await probe.ReadFirstRootAsync(tenant, reference)
            ?? throw new InvalidOperationException("Root checkpoint was not stored.");

        async Task<EfStore.RootImage> Drive(long expected, string label)
        {
            sql.Reset();
            await owner.WokenAsync(null);
            for (var pass = 0; pass < 8; pass++)
            {
                await owner.RunAsync();
                if (await probe.ReadFirstRootAsync(tenant, reference) is { } observed && observed.Revision == expected)
                {
                    Report(label);
                    return observed;
                }
                await Task.Yield();
            }
            throw new InvalidOperationException($"The worker did not commit revision {expected}.");
        }

        void Report(string phaseName) => Console.WriteLine($"{phaseName}: {sql.Commands} commands, {sql.Transactions.Ended} transaction completions, {sql.Commands + sql.Transactions.Ended} round trips");
    }

    private sealed record StoredText(int StateBytes, int HeaderBytes, int OtherBytes);
}
