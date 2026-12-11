using System.Diagnostics;
using Elsa.ActorFoundation.Hosting;
using Elsa.ActorFoundation.TestSupport;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

internal static partial class SqliteHostLifetimeChecks
{
    private const string HeldReplyKind = "sqlite-held-replies";

    internal static async Task<int> RunHeldRepliesAsync(bool fenceInBatch)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = budget.Token;
        var folder = Directory.CreateTempSubdirectory(HeldReplyKind);
        try
        {
            var path = Path.Combine(folder.FullName, "held.db");
            await InstallFoundationAsync(path, HeldReplyKind, token);
            var scope = EmbeddedTenant.Bind(HeldReplyKind);
            var other = ContractScopes.Bind("other-tenant");
            var replies = SqliteEmbeddedHosting.CreateRequests(path, "held", HeldReplyKind);
            var ingress = await SqliteEmbeddedHosting.OpenFoundationWithRequestsAsync(path, HeldReplyKind, replies, token);
            var start = new Contract.Target.Start(new(HeldReplyKind, "held"));
            var actor = new HeldReplyActor();
            var definitions = new SqliteAdmissionDefinitions();
            var reader = new EfStore(() => OpenFoundationDb(path, definitions), postgres: false);
            await using var db = OpenFoundationDb(path);

            await ExpectFoundationFailureAsync<ArgumentException>(() => SqliteEmbeddedHosting.StartFoundationAsync(path, "other",
                actor, _ => { }, cancellationToken: token, requests: replies), "the owner refuses an edge bound to another node");
            var secondPath = Path.Combine(folder.FullName, "other.db");
            await InstallFoundationAsync(secondPath, HeldReplyKind, token);
            await ExpectFoundationFailureAsync<ArgumentException>(() =>
                SqliteEmbeddedHosting.OpenFoundationWithRequestsAsync(secondPath, HeldReplyKind, replies, token),
                "ingress refuses an edge bound to another SQLite file");

            await using var service = OpenHost("held", actor, replies);
            await service.StartAsync(token);
            var duplicateEdge = SqliteEmbeddedHosting.CreateRequests(path, "held", HeldReplyKind);
            await ExpectFoundationFailureAsync<ArgumentException>(() =>
                SqliteEmbeddedHosting.OpenFoundationWithRequestsAsync(path, HeldReplyKind, duplicateEdge, token),
                "the live owner refuses a different reply registry with the same configuration");
            var pendingStart = RequestAsync(scope, start, "start", Contract.Kinds.Start, 20_000);
            var root = await actor.StartEntered.Task.WaitAsync(token);
            var exact = new Contract.Target.Ref(root);
            var creator = await db.Messages.AsNoTracking().SingleAsync(row => row.InboxScope == 0, token);
            Require(!pendingStart.IsCompleted && creator is { ReplyTo: not null, Done: false } &&
                await reader.ReadFirstRootAsync(scope.Tenant, root.Id, token) is null,
                "a held start waits on its durable creator before the first checkpoint");
            var missingWhenPending = await RequestAsync(scope, exact, "before-bind", "complete", 5_000);
            Require(missingWhenPending is { Error: "missing" }, "a held direct call needs the exact root to have a checkpoint");
            var duplicateStart = await RequestAsync(scope, start, "start", Contract.Kinds.Start, 700);
            Require(duplicateStart is { Error: "timeout", Status: null } && !pendingStart.IsCompleted &&
                await db.Messages.CountAsync(token) == 1, "a repeated start waits independently and admits no extra creator");

            await using var contender = OpenFoundationDb(path);
            await contender.Database.OpenConnectionAsync(token);
            var connection = (SqliteConnection)contender.Database.GetDbConnection();
            await using (var writer = connection.BeginTransaction(deferred: false))
            {
                actor.ReleaseStart.TrySetResult();
                await actor.StartReturned.Task.WaitAsync(token);
                Require(await Task.WhenAny(pendingStart, Task.Delay(300, token)) != pendingStart &&
                    await reader.ReadFirstRootAsync(scope.Tenant, root.Id, token) is null,
                    "the caller stays held while the returned turn cannot acquire the checkpoint writer");
            }
            Require(await pendingStart is { Channel: Request.Response, Item: "started", Error: null } &&
                await reader.ReadFirstRootAsync(scope.Tenant, root.Id, token) is { Revision: 1, Status: InstanceStatus.Running },
                "the release after commit answers the caller and leaves its first checkpoint readable");
            var crossTenant = await RequestAsync(other, exact, "cross-tenant", "complete", 5_000);
            Require(crossTenant is { Error: "missing" }, "a different tenant cannot request work on the root reference");

            const string contendedOperation = "contended";
            Task stopping;
            await using (var writer = connection.BeginTransaction(deferred: false))
            {
                var contended = RequestAsync(scope, exact, contendedOperation, "complete", 200);
                Require(await contended.WaitAsync(TimeSpan.FromSeconds(1.4), token) is
                    { Error: "timeout", Status: Contract.ActorStatus.Running },
                    "a short caller deadline expires while another transaction still holds the writer");
                Require(!await db.Messages.AnyAsync(token), "the contended request has no durable input");
                stopping = service.StopAsync(token);
                await Task.Delay(300, token);
            }

            await stopping;
            Require(service.LastError is null, "the SQLite reply owner stops cleanly");
            Require(HostLockReleased(path), "a stopped owner waits for its abandoned reply write and closes the file");
            var earlier = await ingress.SendAsync(scope, exact, "earlier", "earlier", cancellationToken: token);
            Require(earlier.Outcome == Contract.AdmissionOutcome.Accepted, "the ordinary input is admitted before its held successor");
            var pendingEnd = RequestAsync(scope, exact, "complete", "complete", 20_000);
            List<MessageEntity> pendingRows;
            do
            {
                pendingRows = await db.Messages.AsNoTracking().Where(row => !row.Done).OrderBy(row => row.Seq).ToListAsync(token);
                if (pendingRows.Count < 2) await Task.Delay(20, token);
            } while (pendingRows.Count < 2);
            Require(pendingRows is [{ Kind: "earlier", ReplyTo: null }, { Kind: "complete", ReplyTo: not null }],
                "the ready FIFO stores the ordinary occurrence before the held occurrence");
            await using var resumed = OpenHost("held", actor, replies);
            await resumed.StartAsync(token);
            await actor.EndEntered.Task.WaitAsync(token);
            var direct = await db.Messages.AsNoTracking().SingleAsync(row => row.ReplyTo != null, token);
            Require(direct.InboxScope == InboxKey.FoundationOccurrenceScope && direct.ReplyTo is not null &&
                direct.Start?.StartsWith(RootAdmissionWire.HeldDirectPrefix, StringComparison.Ordinal) == true &&
                !pendingEnd.IsCompleted && await db.Messages.AnyAsync(row => row.Kind == "earlier" && row.Done, token) &&
                await reader.ReadFirstRootAsync(scope.Tenant, root.Id, token) is { Revision: 2, Status: InstanceStatus.Running },
                "the worker commits the earlier input before entering the held turn alone");
            var duplicateEnd = await RequestAsync(scope, exact, "complete", "complete", 700);
            Require(duplicateEnd is { Error: "timeout", Status: Contract.ActorStatus.Running } &&
                await db.Messages.CountAsync(row => row.ReplyTo != null && !row.Done, token) == 1, "a duplicate direct request times out with the committed live status");

            actor.ReleaseEnd.TrySetResult();
            Require(await pendingEnd is { Channel: Request.Response, Item: "direct", Error: null },
                "the response arrives before the terminal notification from the same turn");
            var checkpoint = await reader.ReadFirstRootAsync(scope.Tenant, root.Id, token);
            Require(checkpoint is { Status: InstanceStatus.Finished, Revision: 3, TerminalRevision: 3 } &&
                await db.Messages.CountAsync(token) == 2 &&
                await db.Messages.AllAsync(row => row.Done && row.ReplyTo == null && row.Start == null && row.Payload == null, token),
                "the terminal checkpoint consumes the FIFO and clears the held route");
            var abandonedDigest = FoundationRootCreator.OperationDigest(contendedOperation);
            Require(!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM "FoundationDirectReceipts" WHERE "Operation" = {abandonedDigest}) AS "Value"
                """).SingleAsync(token), "the cancelled writer leaves no receipt after the next admission has committed");
            var expired = await RequestAsync(scope, exact, "late", "complete", -1);
            Require(expired is { Error: "timeout", Status: Contract.ActorStatus.Finished } &&
                await db.Messages.CountAsync(token) == 2, "an expired call reports the committed terminal status without admission");

            using var duplicateLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
            var waitingDuplicate = RequestAsync(scope, exact, "complete", "complete", 20_000, duplicateLifetime.Token);
            await Task.Delay(100, token);
            await resumed.StopAsync(token);
            Require(resumed.LastError is null, "the resumed SQLite reply owner stops cleanly");

            var abandoned = await RequestAsync(scope, start, "abandoned", Contract.Kinds.Start, 700);
            Require(abandoned is { Error: "timeout", Status: null } &&
                await db.Messages.AnyAsync(row => row.InboxScope == 0 && row.ReplyTo != null && !row.Done, token),
                "a caller can time out while its durable held creator remains pending");
            var replacement = new HeldReplyActor();
            replacement.ReleaseStart.TrySetResult();
            await using var recovery = OpenHost("replacement", replacement, null);
            await recovery.StartAsync(token);
            Require(!waitingDuplicate.IsCompleted, "a long-lived duplicate caller does not keep the stopped owner's file lease");
            duplicateLifetime.Cancel();
            await ExpectFoundationFailureAsync<OperationCanceledException>(() => waitingDuplicate,
                "the disconnected duplicate remains separately cancellable");
            var recovered = await replacement.StartEntered.Task.WaitAsync(token);
            await WaitForRootAsync(reader, scope.Tenant, recovered, 1, token);
            Require(await reader.ReadFirstRootAsync(scope.Tenant, recovered.Id, token) is { Status: InstanceStatus.Running } &&
                !await db.Messages.AnyAsync(row => row.InboxScope == 0, token),
                "a new owner commits the durable creator after the caller's reply registration has gone");
            await recovery.StopAsync(token);
            Require(recovery.LastError is null, "the replacement stops cleanly");

            var peerDeadline = await replies.ReadClockAsync(token) + 20_000;
            var beforePeer = ingress.RequestAsync(scope, exact, "complete", "complete", null, null, new(null, peerDeadline), token).AsTask();
            await Task.Delay(100, token);
            Require(!beforePeer.IsCompleted, "the prior process still has a duplicate caller waiting");
            await CheckHeldReplyPeerAsync(path, fenceInBatch, token, async () =>
            {
                Require(await beforePeer.WaitAsync(TimeSpan.FromSeconds(5), token) is { Error: "lost" },
                    "an outstanding caller receives a loss reply when a peer process takes the file");
                await ExpectFoundationFailureAsync<SqliteHostLockException>(() =>
                    ingress.RequestAsync(scope, exact, "new", "complete", null, null, new(null, peerDeadline), token).AsTask(),
                    "new held admission still refuses a file owned by a peer process");
            });
            return 0;

            SqliteEmbeddedHostedService OpenHost(string node, HeldReplyActor executor, SqliteEmbeddedHosting.SqliteDirectRequests? edge) =>
                SqliteEmbeddedHostedService.ForFoundation(path, node, executor, reason => throw new InvalidOperationException(reason),
                    Loops, fenceInBatch, requests: edge);

            async Task<Contract.Reply> RequestAsync(Contract.BoundScope tenant, Contract.Target target, string id, string kind, long remaining,
                CancellationToken? caller = null)
            {
                var deadline = await replies.ReadClockAsync(token) + remaining;
                return await ingress.RequestAsync(tenant, target, id, kind, null, null, new(null, deadline), caller ?? token);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    private static bool HostLockReleased(string path)
    {
        try
        {
            using var probe = new FileStream(path + ".host-lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException) { return false; }
    }

    private static async Task CheckHeldReplyPeerAsync(string path, bool fenceInBatch, CancellationToken token, Func<Task> whileOwned)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
        start.ArgumentList.Add(typeof(SqliteHostLifetimeChecks).Assembly.Location);
        start.ArgumentList.Add("sqlite-held-reply-peer");
        start.ArgumentList.Add(path);
        start.ArgumentList.Add(fenceInBatch ? "in-batch" : "checked");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the SQLite reply peer.");
        try
        {
            Require(await process.StandardOutput.ReadLineAsync(token) == "ready", "a peer process takes the cleanly stopped SQLite file");
            await whileOwned();
            await process.StandardInput.WriteLineAsync("stop");
            await process.WaitForExitAsync(token);
            Require(process.ExitCode == 0, "the reply peer releases the file cleanly");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    internal static async Task<int> RunHeldReplyPeerAsync(string path, bool fenceInBatch)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = budget.Token;
        await using var service = SqliteEmbeddedHostedService.ForFoundation(path, "reply-peer", new HeldReplyActor(),
            reason => throw new InvalidOperationException(reason), Loops, fenceInBatch);
        await service.StartAsync(token);
        Console.WriteLine("ready");
        if (await Console.In.ReadLineAsync(token) != "stop") return 1;
        await service.StopAsync(token);
        return service.LastError is null ? 0 : 1;
    }

    private sealed class HeldReplyActor : Contract.IActorType
    {
        internal TaskCompletionSource<Contract.ActorRef> StartEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseStart { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource StartReturned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource EndEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseEnd { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Type => HeldReplyKind;
        public bool Withholds(Contract.ActorHeader header) => false;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token) => throw new NotSupportedException();

        public async ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            if (turn.StartSettings is not null)
            {
                StartEntered.TrySetResult(turn.Header.Ref);
                await ReleaseStart.Task.WaitAsync(token);
                turn.State = "\"waiting\"";
                turn.Emit(Request.Response, "started");
                StartReturned.TrySetResult();
                return;
            }
            if (turn.Inbox is [{ Kind: "earlier" }])
            {
                turn.Record(new { Step = "earlier" });
                return;
            }
            if (turn.Inbox is not [{ Kind: "complete" }])
                throw new InvalidOperationException("Expected exactly one direct input.");
            EndEntered.TrySetResult();
            await ReleaseEnd.Task.WaitAsync(token);
            turn.Emit(Request.Response, "direct");
            turn.End(Contract.ActorStatus.Finished, "end");
        }
    }
}
