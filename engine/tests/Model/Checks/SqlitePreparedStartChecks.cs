using System.Data.Common;
using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class SqlitePreparedStartChecks
{
    private const string ActorType = "held-root-material-fixture";

    internal static async Task<int> RunAsync()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = budget.Token;
        var scope = ContractScopes.Bind("default");
        var folder = Directory.CreateTempSubdirectory(ActorType);
        try
        {
            var offered = new TaskCompletionSource<PendingRootStart>(TaskCreationOptions.RunContinuationsAsynchronously);
            var refused = new TaskCompletionSource<PendingRootStart>(TaskCreationOptions.RunContinuationsAsynchronously);
            var waitingToLose = new TaskCompletionSource<PendingRootStart>(TaskCreationOptions.RunContinuationsAsynchronously);
            var lose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var expired = new TaskCompletionSource<PendingRootStart>(TaskCreationOptions.RunContinuationsAsynchronously);
            var expiredProtection = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var oneWayPrepared = new TaskCompletionSource<PendingRootStart>(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowOneWay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            // The presence read during a labelled start's protection, when only its preparation row exists (#6350).
            bool? preparedPresence = null;
            SqliteEmbeddedFoundation? presenceReader = null;
            var path = Path.Combine(folder.FullName, "held.db");
            var foundation = OpenFoundation();
            presenceReader = foundation;
            await foundation.InstallAsync(token);
            await CheckDeadlineAfterEnqueueAsync(path, foundation, scope, token);
            var ingress = await foundation.OpenIngressAsync(token);
            var oneWay = foundation.BindProtectedRootStarts(scope);
            var oneWaySpec = new ActorCore.StartSpec(ActorType, "one-way");
            const string oneWayOperation = "protected-one-way";
            var ordinary = await ingress.SendAsync(scope, new ActorCore.Target.Start(oneWaySpec), oneWayOperation,
                ActorCore.Kinds.Start, cancellationToken: token);
            var pending = oneWay.StartAsync(oneWayOperation, oneWaySpec, token).AsTask();
            if (await Task.WhenAny(pending, oneWayPrepared.Task).WaitAsync(token) == pending)
                throw new InvalidOperationException("The one-way call completed before material protection.");
            var oneWayOffer = await oneWayPrepared.Task;
            Require(await foundation.ConfirmPreparedStartAsync(scope, oneWayOffer.Actor, oneWayOffer.Issuance, token) == RootStartProof.Unresolved &&
                    !await foundation.Proofs(scope).HasStartedAsync(oneWayOffer.Actor, oneWayOffer.Issuance, token) &&
                    await foundation.CreateReads().GetAsync(scope, oneWayOffer.Actor, token) is null,
                "a committed preparation alone provides no positive birth proof");
            allowOneWay.SetResult();
            var accepted = await pending;
            Require(ordinary is { Outcome: ActorCore.AdmissionOutcome.Accepted } && ordinary.Actor != oneWayOffer.Actor &&
                    accepted is { Outcome: ActorCore.AdmissionOutcome.Accepted } && accepted.Actor == oneWayOffer.Actor &&
                    await HasOneWayCreatorAsync(path, oneWayOffer, token) &&
                    await foundation.Proofs(scope).HasStartedAsync(oneWayOffer.Actor, oneWayOffer.Issuance, token),
                "one-way start returns its own durable creator without a held reply or a running owner");
            await CheckDeliveryAsync(path, scope, oneWayOffer, token);
            await using (var proof = Open(path))
            {
                var wrongDigest = await PreparedBirthProofWitness.DifferentDigestAsync(proof, scope, oneWayOffer, token);
                Require(!await foundation.Proofs(scope).HasStartedAsync(oneWayOffer.Actor, wrongDigest, token) &&
                        !await foundation.Proofs(ContractScopes.Bind("other")).HasStartedAsync(oneWayOffer.Actor, oneWayOffer.Issuance, token) &&
                        !await foundation.Proofs(scope).HasStartedAsync(ordinary.Actor!.Value, oneWayOffer.Issuance, token),
                    "positive birth proof requires the signed fingerprint, actor and tenant of the accepted birth");
            }
            Require(await oneWay.StartAsync(oneWayOperation, oneWaySpec, token) is
                    { Outcome: ActorCore.AdmissionOutcome.Duplicate, Actor: { } replay } && replay == oneWayOffer.Actor,
                "one-way duplicate returns its exact durable receipt without repinning");
            Require(await oneWay.StartAsync(oneWayOperation, oneWaySpec with { TypeData = "one-way-changed" }, token) is
                    { Outcome: ActorCore.AdmissionOutcome.Refused, Reason: ActorCore.RefusalReason.Conflict, Actor: null },
                "a one-way repeat that would start something else is a conflict, never the first birth");
            Require(await oneWay.StartAsync("one-way-wrong-type", oneWaySpec with { Type = "other-model" }, token) is
                    { Outcome: ActorCore.AdmissionOutcome.Refused, Actor: null }, "one-way start is bound to the configured actor type");
            Require(calls == 1, "the one-way receipt and wrong-type refusal make no additional protection offers");
            await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Pooling = false }.ToString()))
            {
                await connection.OpenAsync(token);
                await using var writer = connection.BeginTransaction(deferred: false);
                var contended = oneWay.StartAsync("one-way-contended", oneWaySpec, token).AsTask();
                using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
                cancelled.CancelAfter(TimeSpan.FromMilliseconds(150));
                try
                {
                    await oneWay.StartAsync("one-way-cancelled", oneWaySpec, cancelled.Token).AsTask()
                        .WaitAsync(TimeSpan.FromSeconds(4), token);
                    throw new InvalidOperationException("A canceled one-way start returned an admission.");
                }
                catch (OperationCanceledException) when (cancelled.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    Console.WriteLine("ok one-way caller cancellation remains cancellation under SQLite contention");
                }
                Require(await contended.WaitAsync(ProtectedStartRules.OneWayBudget + TimeSpan.FromSeconds(4), token) is
                        { Outcome: ActorCore.AdmissionOutcome.Refused, Reason: ActorCore.RefusalReason.NodeBusy, RetryAfter: { }, Actor: null } &&
                        Volatile.Read(ref calls) == 1,
                    "the one-way budget bounds contended SQLite BEGIN IMMEDIATE retries before preparation");
            }

            // Birth labels: the executable label lands on the birth row, and the presence read sees a birth not yet turned.
            var labelled = new Dictionary<string, ActorCore.ActorRef>();
            foreach (var kind in new[] { "finish", "wait", "park" })
            {
                var spec = new ActorCore.StartSpec(ActorType, "labelled-" + kind,
                    Labels: new Dictionary<string, string> { ["definition"] = "labelled", ["executable"] = "exe-" + kind });
                var birth = await oneWay.StartAsync("labelled-" + kind, spec, token);
                Require(birth is { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: not null }, $"a labelled one-way start is admitted ({kind})");
                labelled.Add(kind, birth.Actor!.Value);
            }
            Require(preparedPresence == true,
                "a prepared start that selected an executable is present while only its preparation exists, before its birth");
            Require(await BirthExecutableAsync(path, labelled["finish"].Id, token) == "exe-finish" &&
                    await BirthExecutableAsync(path, oneWayOffer.Actor.Id, token) is null &&
                    await foundation.Proofs(scope).HasLiveExecutableAsync("exe-finish", token) == true &&
                    await foundation.Proofs(scope).HasLiveExecutableAsync("exe-other", token) == false &&
                    await foundation.Proofs(ContractScopes.Bind("other")).HasLiveExecutableAsync("exe-finish", token) == false,
                "a labelled birth records its executable, and a birth that has not turned is present in its own tenant only");
            Require(await oneWay.StartAsync("labelled-finish", new(ActorType, "labelled-finish", Labels: new Dictionary<string, string>
                        { ["definition"] = "labelled", ["executable"] = "exe-other" }), token) is
                    { Outcome: ActorCore.AdmissionOutcome.Refused, Reason: ActorCore.RefusalReason.Conflict },
                "a repeat with other birth labels is a conflict: the labels are part of the creation fingerprint");
            // The birth row keeps the executable in a column for names, which a longer value would overflow on PostgreSQL.
            ValueTask<ActorCore.Admission> StartWithExecutable(int length) => oneWay.StartAsync($"executable-{length}", new(ActorType, "labelled-finish",
                Labels: new Dictionary<string, string> { ["executable"] = new('e', length) }), token);
            Require(await StartWithExecutable(256) is { Outcome: ActorCore.AdmissionOutcome.Accepted } &&
                    await StartWithExecutable(257) is { Outcome: ActorCore.AdmissionOutcome.Refused },
                "an executable label takes at most 256 bytes");
            Require(!Json.Write(new StartSpec("model", "definition")).Contains("Labels", StringComparison.Ordinal),
                "a label-free start serializes as before, so its creation fingerprint is unchanged");

            await using var owner = foundation.CreateHostedService(new TerminalActor(), reason => throw new InvalidOperationException(reason), auxiliaryActor: new Elsa.Workflows.Engine.Model.WorkflowActors.ScheduleActor());
            await owner.StartAsync(token);

            var request = CallAsync("same-operation", "workflow", 20_000);
            if (await Task.WhenAny(request, offered.Task).WaitAsync(token) == request)
                throw new InvalidOperationException("The held request completed before preparation: " + (await request).Error);
            var first = await offered.Task;
            Require(first.Tenant == scope.Tenant && first.Type == ActorType && first.TypeData == "workflow" &&
                    await foundation.ConfirmPreparedStartAsync(scope, first.Actor, first.Issuance, token) == RootStartProof.Unresolved &&
                    await foundation.CreateReads().GetAsync(scope, first.Actor, token) is null,
                "committed preparation can be read while protection runs and publishes no actor before it returns");

            release.SetResult();
            Require(await request is { Channel: Request.Response, Item: "started", Error: null, Actor: { } actor } && actor == first.Actor,
                "the held caller receives its exact protected birth after the owner commits");
            Require(await foundation.ConfirmPreparedStartAsync(scope, first.Actor, first.Issuance, token) == RootStartProof.Unresolved,
                "a finished root keeps its protection before terminal retirement");
            var duplicate = await CallAsync("same-operation", "workflow", 600);
            Require(duplicate.Error == "timeout" && Volatile.Read(ref calls) == 2,
                $"a live operation receipt bypasses new protection and keeps the legacy duplicate reply behavior ({duplicate.Error}, {Volatile.Read(ref calls)} protection calls)");

            var refusalReply = await CallAsync("refused-operation", "refuse", 10_000);
            var second = await refused.Task.WaitAsync(token);
            Require(refusalReply.RefusalReason == ActorCore.RefusalReason.TargetMismatch &&
                    await foundation.ConfirmPreparedStartAsync(scope, second.Actor, second.Issuance, token) == RootStartProof.PreparationDisarmed &&
                    !await foundation.Proofs(scope).HasStartedAsync(second.Actor, second.Issuance, token),
                "a definitive protection refusal disarms the exact preparation without an actor birth");

            var competing = CallAsync("competing-operation", "loses", 2_500);
            if (await Task.WhenAny(competing, waitingToLose.Task).WaitAsync(token) == competing)
                throw new InvalidOperationException("The competing request did not enter protection.");
            var loser = await waitingToLose.Task;
            Require((await ingress.SendAsync(scope, new ActorCore.Target.Start(new(ActorType, "winner")),
                        "competing-operation", ActorCore.Kinds.Start, cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                "ordinary ingress can win the operation while the protected caller waits");
            lose.SetResult();
            Require(await competing is { Error: "timeout", RefusalReason: null } &&
                    await foundation.ConfirmPreparedStartAsync(scope, loser.Actor, loser.Issuance, token) == RootStartProof.PreparationDisarmed,
                "the refused preparation replays its live winning receipt without attaching a caller");

            var expiredCall = CallAsync("expired-operation", "expire", 1_500);
            if (await Task.WhenAny(expiredCall, expired.Task).WaitAsync(token) == expiredCall)
                throw new InvalidOperationException("The expiry witness did not enter protection.");
            var late = await expired.Task;
            Require((await expiredCall).Error == "timeout", "the held deadline expires while material protection is pending");
            expiredProtection.TrySetResult(true);
            while (await foundation.PrunePreparedStartsAsync(scope, token) == 0) await Task.Delay(20, token);
            Require(await foundation.ConfirmPreparedStartAsync(scope, late.Actor, late.Issuance, token) == RootStartProof.PreparationDisarmed &&
                    !await foundation.Proofs(scope).HasStartedAsync(late.Actor, late.Issuance, token),
                "pruning durably disarms an expired preparation before reporting absence");

            var oneWayTerminal = await foundation.CreateReads().GetAsync(scope, oneWayOffer.Actor, token);
            Require(oneWayTerminal is { Header.Status: ActorCore.ActorStatus.Finished } &&
                    await foundation.ConfirmPreparedStartAsync(scope, oneWayOffer.Actor, oneWayOffer.Issuance, token) == RootStartProof.Unresolved,
                "the one-way creator finishes on the owner and remains protected until retirement");
            await using (var proof = Open(path))
                await PreparedBirthProofWitness.ExpireReceiptAsync(proof, scope, oneWayOffer, token);
            Require(await foundation.Proofs(scope).HasStartedAsync(oneWayOffer.Actor, oneWayOffer.Issuance, token),
                "the exact birth still proves commitment after its ordinary operation receipt expires and is removed");
            var reads = foundation.CreateReads();
            var views = new Dictionary<string, ActorCore.ActorView>();
            foreach (var (kind, root) in labelled)
            {
                ActorCore.ActorView? view;
                while ((view = await reads.GetAsync(scope, root, token)) is null ||
                       kind == "park" && view.Park is null || kind == "finish" && view.Header.Status != ActorCore.ActorStatus.Finished)
                    await Task.Delay(25, token);
                views.Add(kind, view);
            }
            Require(views.Values.All(view => view.Header.Labels.Count == 2 && view.Header.Labels["definition"] == "labelled") &&
                    views.All(pair => pair.Value.Header.Labels["executable"] == "exe-" + pair.Key) &&
                    views["wait"].Header.Status == ActorCore.ActorStatus.Running &&
                    views["park"] is { Header.Status: ActorCore.ActorStatus.Faulted, Park: not null },
                "the first header carries the birth labels, a creator park included");
            foreach (var kind in labelled.Keys)
                Require(await foundation.Proofs(scope).HasLiveExecutableAsync("exe-" + kind, token) == true,
                    $"a non-retired root keeps its executable present ({kind})");
            var policies = foundation.RetentionPolicies;
            Require(await policies.TryApplyRetentionPolicyAsync(scope, 0, new(Finished: TimeSpan.Zero), long.MaxValue, cancellationToken: token) is
                { Outcome: ActorCore.ActorRetentionPolicyChangeOutcome.Applied }, "the host configures eligibility for terminal retirement");
            await new RetentionSweepChecks(policies, new TerminalActor(), scope, () => Open(path), token).SweepAsync();
            Require(await foundation.ConfirmPreparedStartAsync(scope, first.Actor, first.Issuance, token) == RootStartProof.BirthRetired &&
                    await foundation.ConfirmPreparedStartAsync(scope, oneWayOffer.Actor, oneWayOffer.Issuance, token) == RootStartProof.BirthRetired,
                "retention deletes the protected root and the one-way root, and their births prove it");
            Require(await foundation.ConfirmPreparedStartAsync(ContractScopes.Bind("other"), first.Actor, first.Issuance, token) ==
                    RootStartProof.Unresolved, "retirement proof stays bound to the original tenant");
            Require(await foundation.Proofs(scope).HasStartedAsync(oneWayOffer.Actor, oneWayOffer.Issuance, token),
                "the retained birth survives terminal actor retirement and receipt removal");
            Require(await foundation.Proofs(scope).HasLiveExecutableAsync("exe-finish", token) == false, "retention deletes the finished labelled root");
            Require(await foundation.Proofs(scope).HasLiveExecutableAsync("exe-wait", token) == true,
                "retiring the only root of an executable leaves it absent, and other executables stay present");
            await owner.StopAsync(token);
            Require(owner.LastError is null, "the SQLite owner stops cleanly with prepared starts installed");
            var reopened = OpenFoundation();
            await reopened.InstallAsync(token);
            Require(await reopened.Proofs(scope).HasStartedAsync(oneWayOffer.Actor, oneWayOffer.Issuance, token),
                "a fresh SQLite Foundation can prove the same retired birth after the owner stops");
            // The same reference and fingerprint do not prove that the issued first revision ran.
            await using (var db = Open(path))
            {
                var reference = oneWayOffer.Actor.Id;
                Require(await db.Database.ExecuteSqlAsync($"""
                    UPDATE "elsa_engine_root" SET "FirstRevision" = "FirstRevision" + 1 WHERE "Reference" = {reference}
                    """, token) == 1, "the retained birth now names a later first revision");
                try
                {
                    Require(!await reopened.Proofs(scope).HasStartedAsync(oneWayOffer.Actor, oneWayOffer.Issuance, token) &&
                            await reopened.ConfirmPreparedStartAsync(scope, oneWayOffer.Actor, oneWayOffer.Issuance, token) == RootStartProof.Unresolved,
                        "a different first revision proves neither an exact birth nor permission to release the executable");
                }
                finally
                {
                    await db.Database.ExecuteSqlAsync($"""
                        UPDATE "elsa_engine_root" SET "FirstRevision" = "FirstRevision" - 1 WHERE "Reference" = {reference}
                        """, token);
                }
            }
            Require(await reopened.ConfirmPreparedStartAsync(scope, oneWayOffer.Actor, oneWayOffer.Issuance, token) == RootStartProof.BirthRetired,
                "restoring the issued first revision restores the retirement proof");
            return 0;

            SqliteEmbeddedFoundation OpenFoundation() => SqliteEmbeddedFoundation.WithRootStartProtection(path,
                "prepared-start-owner", ActorType, ProtectAsync, RootAdmissionPressure.DefaultTenantRequestsPerSecond);

            async ValueTask<bool> ProtectAsync(PendingRootStart start, CancellationToken ct)
            {
                if (start.TypeData.StartsWith("labelled-", StringComparison.Ordinal))
                {
                    if (start.TypeData == "labelled-finish" && presenceReader is { } reader)
                        preparedPresence = await reader.Proofs(scope).HasLiveExecutableAsync("exe-finish", ct);
                    return true;
                }
                Interlocked.Increment(ref calls);
                if (start.TypeData == "one-way")
                {
                    oneWayPrepared.SetResult(start);
                    await allowOneWay.Task.WaitAsync(ct);
                    return true;
                }
                if (start.TypeData == "refuse")
                {
                    refused.SetResult(start);
                    return false;
                }
                if (start.TypeData == "expire")
                {
                    expired.SetResult(start);
                    return expiredProtection.Task.GetAwaiter().GetResult();
                }
                if (start.TypeData == "loses")
                {
                    waitingToLose.SetResult(start);
                    await lose.Task.WaitAsync(ct);
                    return false;
                }
                offered.SetResult(start);
                await release.Task.WaitAsync(ct);
                return true;
            }

            async Task<ActorCore.Reply> CallAsync(string operation, string definition, int milliseconds)
            {
                var deadline = await foundation.ReadClockAsync(token) + milliseconds;
                return await ingress.RequestAsync(scope, new ActorCore.Target.Start(new(ActorType, definition)), operation,
                    ActorCore.Kinds.Start, null, null, new(null, deadline), token);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    private static EngineDb Open(string path)
    {
        var options = new DbContextOptionsBuilder<EngineDb>().UseSqlite(new SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false }.ToString()).Options;
        return new EngineDb(options);
    }

    private static async Task<string?> BirthExecutableAsync(string path, string reference, CancellationToken token)
    {
        await using var db = Open(path);
        return await db.Database.SqlQuery<string?>($"""
            SELECT "Executable" AS "Value" FROM "elsa_engine_root" WHERE "Reference" = {reference}
            """).SingleAsync(token);
    }

    private static async Task<bool> HasOneWayCreatorAsync(string path, PendingRootStart offer, CancellationToken token)
    {
        await using var db = Open(path);
        return await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "elsa_engine_root" b JOIN "elsa_engine_message" m ON m."Id" = b."Creator"
                WHERE b."Tenant" = {offer.Tenant} AND b."Reference" = {offer.Actor.Id} AND m."ReplyTo" IS NULL)
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_prepared_start" WHERE "Reference" = {offer.Actor.Id}) AS "Value"
            """).SingleAsync(token);
    }

    private static async Task CheckDeliveryAsync(string path, ActorCore.BoundScope scope, PendingRootStart offer, CancellationToken token)
    {
        await using var db = Open(path);
        var key = (await StoreIssuer.ReadAsync(db, token)).Key;
        var birth = PreparedStartRules.Verify(key, scope, offer.Actor, offer.Issuance)
            ?? throw new InvalidOperationException("The protected start did not issue a valid identity.");
        var wake = new OwnerWake();
        var signal = IWakeSignal.InProcess();
        var partitions = new List<int>();
        signal.Listen(actor => partitions.Add(actor.Partition));
        wake.Attach(signal);
        var delivery = new DeliveryStore(() => Open(path), wake);
        var messages = new MessageAdmission(delivery, TimeSpan.FromHours(1), pressure: null);
        var message = new DirectMessage(scope.Tenant, offer.Actor.Id, "before-first-turn", "follow-up", null);
        Require(await messages.AdmitAsync(message, token) is { Outcome: ActorCore.AdmissionOutcome.Accepted } &&
                await messages.AdmitAsync(message, token) is { Outcome: ActorCore.AdmissionOutcome.Duplicate } &&
                partitions.SequenceEqual([birth.Partition]) &&
                await db.Messages.CountAsync(row => row.Target == birth.Actor && row.Kind == message.Kind, token) == 1,
            "delivery to a protected birth before its first turn writes one message and wakes its owner once across retry");
    }

    private static async Task CheckDeadlineAfterEnqueueAsync(string path, SqliteEmbeddedFoundation foundation, ActorCore.BoundScope scope,
        CancellationToken token)
    {
        var deadline = await foundation.ReadClockAsync(token) + 2_000;
        var pause = new WaitForEnqueueDeadline(deadline);
        var options = new DbContextOptionsBuilder<EngineDb>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString())
            .AddInterceptors(pause).Options;
        EngineDb Open() => new EngineDb(options);
        var wake = new OwnerWake();
        var signal = IWakeSignal.InProcess();
        var woken = false;
        signal.Listen(_ => woken = true);
        wake.Attach(signal);
        var admission = new RootAdmission(Open, TimeSpan.FromHours(1), wake: wake);
        var caller = new Requests().OpenBound("deadline-during-enqueue", deadline, scope.Tenant, null);
        var request = new HeldRootRequest(scope.Tenant, "prepared-start-owner", caller, ReleaseBeforeCommit: false, KeepFor: null);
        PendingRootStart? offered = null;
        var starts = new ProtectedRootAdmission(admission.Store, TimeSpan.FromHours(1), pressure: null);
        var result = await starts.AdmitAsync(new(request.Tenant, caller.Id, new StartSpec(ActorType, "deadline"),
            Reply: new(request.Address, deadline)), (start, _) => { offered = start; return ValueTask.FromResult(true); }, token, token);
        var offer = offered ?? throw new InvalidOperationException("The deadline witness did not issue a protection offer.");
        await using var db = Open();
        var key = (await StoreIssuer.ReadAsync(db, token)).Key;
        var stage = PreparedStartRules.Verify(key, scope, offer.Actor, offer.Issuance)
            ?? throw new InvalidOperationException("The deadline witness did not prepare an exact root.");
        var rolledBack = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "elsa_engine_prepared_start" WHERE "Reference" = {stage.Reference})
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_root" WHERE "Reference" = {stage.Reference})
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_start_receipt" WHERE "Operation" = {stage.Operation})
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_message" WHERE "Target" = {stage.Actor}) AS "Value"
            """).SingleAsync(token);
        Require(result is null && pause.Reached && rolledBack,
            "a protected held start crossing the SQLite deadline after enqueue rolls back the birth, receipt, creator and stage consumption");
        Require(!woken, "a rolled back creator does not wake the owner");
        Require(await foundation.ConfirmPreparedStartAsync(scope, offer.Actor, offer.Issuance, token) == RootStartProof.PreparationDisarmed,
            "the expired preparation can subsequently be disarmed and durably proved absent");
    }

    private sealed class WaitForEnqueueDeadline(long deadline) : DbCommandInterceptor
    {
        internal bool Reached { get; private set; }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.TrimStart().StartsWith("INSERT INTO \"elsa_engine_message\"", StringComparison.Ordinal))
                return result;
            await using var clock = command.Connection!.CreateCommand();
            clock.Transaction = command.Transaction;
            clock.CommandText = "SELECT " + SqliteCommitDialect.MillisecondClock;
            while ((long)(await clock.ExecuteScalarAsync(cancellationToken))! < deadline)
                await Task.Delay(15, cancellationToken);
            Reached = true;
            return result;
        }
    }

    private static void Require(bool result, string description)
    {
        if (!result) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }

    private sealed class TerminalActor : ActorCore.IActorType
    {
        public string Type => ActorType;
        public bool Withholds(ActorCore.ActorHeader header) => false;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken token) => throw new NotSupportedException();

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken token)
        {
            if (turn.Header.TypeData == "labelled-park") throw new InvalidOperationException("The labelled root parks at birth.");
            if (turn.Header.TypeData == "labelled-wait")
            {
                turn.State = "\"waiting\"";
                return ValueTask.CompletedTask;
            }
            turn.State = "\"started\"";
            turn.Emit(Request.Response, "started");
            turn.End(ActorCore.ActorStatus.Finished);
            return ValueTask.CompletedTask;
        }
    }
}
