using System.Data.Common;
using System.Diagnostics;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static partial class SqliteHostLifetimeChecks
{
    private static readonly LoopOptions Loops = new()
    {
        PollInterval = TimeSpan.FromMilliseconds(25),
        BalanceEvery = TimeSpan.FromMilliseconds(100),
        Window = TimeSpan.FromSeconds(2)
    };

    private const string LifetimeKind = "sqlite-host-lifetime";
    private const string WaitingState = "\"waiting\"";
    private const string AdvancedState = "\"advanced\"";

    internal static async Task<int> RunAsync(bool fenceInBatch)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        var token = budget.Token;
        var directory = Directory.CreateTempSubdirectory(LifetimeKind);
        try
        {
            var path = Path.Combine(directory.FullName, "foundation.db");
            await ExpectFailureAsync<ArgumentException>(() => SqliteEmbeddedHosting.StartFoundationAsync(path, "invalid",
                new LifetimeActor { Type = "" }, _ => { }, cancellationToken: token),
                "host startup refuses an empty configured actor type before opening the file");
            await InstallAsync(path, LifetimeKind, token);
            var scope = EmbeddedTenant.Bind(LifetimeKind);
            await CheckWideFenceAsync(Path.Combine(directory.FullName, "wide.db"), scope, fenceInBatch, token);
            await CheckFailedCommitRollsBackAsync(Path.Combine(directory.FullName, "rollback.db"), scope, fenceInBatch, token);
            var ingress = await SqliteEmbeddedHosting.OpenFoundationAsync(path, LifetimeKind, cancellationToken: token);
            var slow = await AdmitStartAsync(ingress, scope, "slow", token);
            var sibling = await AdmitStartAsync(ingress, scope, "sibling", token);
            var store = new EfStore(() => OpenDb(path), postgres: false, fenceInBatch);
            await store.PrepareOwnerAsync(token);
            store.BindSqliteWorkerNode();
            var fence = (await store.TakeAsync([0], "reader", Defaults.Lease, token)).Taken.Single();
            var polled = await store.PollAsync([fence], TimeSpan.Zero, 8, token);
            Require(polled.Messages.Count == 2 && polled.Messages.All(message => message.Message.FoundationRootBinding is not null),
                "the owned-set poll discovers both exact creator envelopes");
            Require((await store.LoadAsync(polled.Messages.Select(message => message.Message.Target.Id).ToArray(), token)).Count == 0,
                "admitted creators have no checkpoint before binding");
            var stale = await store.CommitAsync(new(0, fence.Epoch - 1, fence.Position, Defaults.Lease, false, [],
                polled.Messages.Select(message => message.Message.InboxKey).ToArray(), []), token);
            Require(!stale.Landed, "a stale fence refuses the mark of the admitted creator rows");
            await store.ReleaseAsync(fence.Partition, fence.Epoch, token);
            var actor = new LifetimeActor();
            var next = new LifetimeActor(acceptStart: false);
            await using var first = Service(path, "first", actor, fenceInBatch, reason => throw new InvalidOperationException(reason));
            await using var replacement = Service(path, "replacement", next, fenceInBatch, reason => throw new InvalidOperationException(reason));
            await using (var db = OpenDb(path))
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER fixture_release_after_checkpoint BEFORE UPDATE OF "Owner" ON "elsa_engine_partition"
                    WHEN OLD."Owner" = 'first' AND NEW."Owner" IS NULL AND (SELECT count(*) FROM "elsa_engine_actor") < 2
                    BEGIN SELECT RAISE(ABORT, 'ownership released before the checkpoints committed'); END
                    """, token);
            await first.StartAsync(token);
            await RequireRefusedAsync(replacement, token);
            await RunPeerAsync("refused", path, fenceInBatch, token);
            if (!OperatingSystem.IsWindows())
            {
                var alias = Path.Combine(directory.FullName, "alias.db");
                File.CreateSymbolicLink(alias, path);
                await RunPeerAsync("refused", alias, fenceInBatch, token);
            }
            Task? stopping = null;
            try
            {
                await AwaitEntryAsync(first, Task.WhenAll(actor.SlowEntered.Task, actor.SiblingEntered.Task), token);
                var (owner, epoch) = await FenceAsync(path, token);
                var firstLease = await LeaseAsync(path, "first", token);
                stopping = first.StopAsync(token);
                Require(owner == "first" && !stopping.IsCompleted && await ReadRootAsync(slow) is null,
                    "the shipped host waits for an entered Foundation turn under its original fence");

                actor.ReleaseSibling.TrySetResult();
                await WaitForRootAsync(store, scope.Tenant, sibling, 1, token);
                Require(!stopping.IsCompleted && await ReadRootAsync(slow) is null &&
                    await ReadRootAsync(sibling) is { State: WaitingState }, "a sibling's qualified creator commits during the drain");

                using var joined = new CancellationTokenSource();
                var joining = first.StopAsync(joined.Token);
                joined.Cancel();
                await RequireCancellationAsync(joining, joined.Token, token);
                await Task.Delay(Defaults.Lease, token);
                Require(!stopping.IsCompleted && await FenceAsync(path, token) == ("first", epoch) &&
                    await LeaseAsync(path, "first", token) > firstLease,
                    "the shipped host renews its lease while draining an entered turn, even after a joining stop times out");

                actor.ReleaseSlow.TrySetResult();
                await stopping.WaitAsync(token);
                Require(await FenceAsync(path, token) == (null, epoch) && first.LastError is null &&
                    await ReadRootAsync(slow) is { Revision: 1, State: WaitingState },
                    "the shipped host commits the creator and releases the same fence cleanly");

                await replacement.StartAsync(token);
                Require(await SendAsync("advance") is { Outcome: Contract.AdmissionOutcome.Accepted },
                    "the replacement accepts a direct continuation of the committed root");
                await WaitForRootAsync(store, scope.Tenant, slow, 2, token);
                Require(await ReadRootAsync(slow) is { Status: InstanceStatus.Running, State: AdvancedState, TerminalRevision: null },
                    "a direct turn persists its Running checkpoint and leaves its terminal mark empty");

                Require(await SendAsync("late", new(DueAt: long.MaxValue)) is { Outcome: Contract.AdmissionOutcome.Accepted }
                    && await SendAsync("complete") is { Outcome: Contract.AdmissionOutcome.Accepted },
                    "a future input and a ready completion are admitted before the terminal checkpoint");
                await WaitForRootAsync(store, scope.Tenant, slow, 3, token);
                var (nextOwner, nextEpoch) = await FenceAsync(path, token);
                var finished = await ReadRootAsync(slow);
                Require(nextOwner == "replacement" && nextEpoch > epoch && next.Turns == 2 &&
                    finished is { Status: InstanceStatus.Finished, TerminalRevision: 3 },
                    "the replacement resumes the saved checkpoint and commits its terminal mark under a newer fence");

                Require(await SendAsync("complete") is { Outcome: Contract.AdmissionOutcome.Duplicate }, "the terminal root replays its direct receipt");
                await using (var db = OpenDb(path))
                {
                    var actorId = finished!.Actor.Id;
                    Require(await db.Messages.Where(row => row.Target == actorId && row.Due == long.MaxValue && !row.Done)
                            .ExecuteUpdateAsync(setter => setter.SetProperty(row => row.Due, 0L), token) == 1,
                        "the later input becomes ready only after the terminal checkpoint");
                    var pending = db.Messages.AsNoTracking().Where(row => row.Target == actorId && !row.Done);
                    while (await pending.AnyAsync(token)) await Task.Delay(25, token);
                    var revisions = await db.Journal.AsNoTracking().Where(entry => entry.Actor == actorId)
                        .OrderBy(entry => entry.Position).Select(entry => entry.Revision).ToArrayAsync(token);
                    Require(revisions is [1, 2, 3] && next.Turns == 2,
                        $"terminal settlement leaves two model turns and revisions 1, 2, 3 (turns {next.Turns}, revisions {string.Join(", ", revisions)})");
                    Require(await db.Messages.AsNoTracking().CountAsync(row =>
                            row.Target == actorId && row.Done && row.Payload == null && row.Start == null, token) == 3,
                        "all three direct occurrences are scrubbed");
                }
                await replacement.DisposeAsync();
                Require(await FenceAsync(path, token) == (null, nextEpoch) && replacement.LastError is null,
                    "disposing the idle replacement releases shipped ownership cleanly");
            }
            finally
            {
                actor.ReleaseSlow.TrySetResult();
                actor.ReleaseSibling.TrySetResult();
                if (stopping is not null) await stopping.WaitAsync(token);
            }

            await CheckRetiredReplyLeaseAsync(Path.Combine(directory.FullName, "reply-drain.db"), fenceInBatch, token);
            await RunPeerAsync("start", path, fenceInBatch, token);
            foreach (var mode in new[] { "kill", "dispose", "fault", "stuck" })
            {
                var deadlinePath = Path.Combine(directory.FullName, mode + ".db");
                await InstallAsync(deadlinePath, LifetimeKind, token);
                await RunPeerAsync(mode, deadlinePath, fenceInBatch, token);
                await RunPeerAsync("recover", deadlinePath, fenceInBatch, token);
            }
            return 0;

            Task<EfStore.RootImage?> ReadRootAsync(Contract.ActorRef actorRef) => store.ReadFirstRootAsync(scope.Tenant, actorRef.Id, token);
            ValueTask<Contract.Admission> SendAsync(string kind, Contract.AddOptions? options = null) =>
                ingress.SendAsync(scope, new Contract.Target.Ref(slow), kind, kind, options: options, cancellationToken: token);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task CheckRetiredReplyLeaseAsync(string path, bool fenceInBatch, CancellationToken token)
    {
        await ProductStore.InstallSqliteAsync(path, LifetimeKind, token);
        var oldRequests = SqliteEmbeddedHosting.CreateRequests(path, "reply-owner", LifetimeKind);
        using var lease = oldRequests.AcquireReplyLease();
        await ExpectFailureAsync<ArgumentException>(() => ProductStore.InstallSqliteAsync(path, LifetimeKind, token),
            "installation refuses an unrelated reply edge");

        await using (var owner = await SqliteEmbeddedHosting.StartFoundationAsync(path, "reply-owner", new LifetimeActor(),
            reason => throw new InvalidOperationException(reason), Loops, fenceInBatch, token, requests: oldRequests))
        {
            await ExpectFailureAsync<SqliteHostLockException>(() => ProductStore.InstallSqliteAsync(path, LifetimeKind, token),
                "installation still refuses an active Embedded owner");
        }

        using var cancelInstall = new CancellationTokenSource();
        var interrupted = ProductStore.InstallSqliteAsync(path, LifetimeKind, cancelInstall.Token);
        Require(!interrupted.IsCompleted, "installation waits for a reply lease left by the stopped owner");
        cancelInstall.Cancel();
        await RequireCancellationAsync(interrupted, cancelInstall.Token, token);
        await ExpectFailureAsync<OperationCanceledException>(() =>
        {
            using var canceledReply = oldRequests.AcquireReplyLease(cancelInstall.Token);
            return Task.CompletedTask;
        }, "a canceled request cannot prolong the retired reply edge");

        var install = ProductStore.InstallSqliteAsync(path, LifetimeKind, token);
        var nextRequests = SqliteEmbeddedHosting.CreateRequests(path, "reply-successor", LifetimeKind);
        using var cancelOwner = new CancellationTokenSource();
        var deferredOwner = SqliteEmbeddedHosting.StartFoundationAsync(path, "reply-successor", new LifetimeActor(),
            reason => throw new InvalidOperationException(reason), Loops, fenceInBatch, cancelOwner.Token, requests: nextRequests);
        Require(!install.IsCompleted && !deferredOwner.IsCompleted,
            "installation and a successor wait for the retired reply edge to drain");
        cancelOwner.Cancel();
        await RequireCancellationAsync(deferredOwner, cancelOwner.Token, token);

        lease.Dispose();
        await install.WaitAsync(token);
        await using var replacement = await SqliteEmbeddedHosting.StartFoundationAsync(path, "reply-successor", new LifetimeActor(),
            reason => throw new InvalidOperationException(reason), Loops, fenceInBatch, token, requests: nextRequests);
        Require(replacement.LastError is null, "the successor starts after the retired reply lease is released");
    }

    private static async Task CheckWideFenceAsync(string path, Contract.BoundScope scope, bool fenceInBatch, CancellationToken token)
    {
        const int partitions = 1024;
        await InstallAsync(path, LifetimeKind, token, partitions);
        var ingress = await SqliteEmbeddedHosting.OpenFoundationAsync(path, LifetimeKind, cancellationToken: token);
        await using var db = OpenDb(path);
        var rootCount = 0;
        do
        {
            await AdmitStartAsync(ingress, scope, $"wide-{++rootCount}", token);
        } while (await db.Messages.Select(message => message.Partition).Distinct().CountAsync(token) < 2);

        var store = new EfStore(() => OpenDb(path), postgres: false, fenceInBatch);
        await store.PrepareOwnerAsync(token);
        store.BindSqliteWorkerNode();
        var take = await store.TakeAsync(Enumerable.Range(0, partitions).ToArray(), "wide-worker", Defaults.Lease, token);
        var fences = take.Taken.Select(lease => new PartitionFence(lease.Partition, lease.Epoch, lease.Position)).ToArray();
        Require(fences.Length == partitions, "the shipped SQLite writer acquires all 1,024 partitions");
        var polled = await store.PollAsync(fences, TimeSpan.Zero, 8, token);
        var seen = polled.Messages.Select(message => message.Message.InboxKey).ToArray();
        Require(seen.Length == rootCount, "the 1,024-partition poll discovers creators in distinct partitions");

        var home = polled.Messages[0].Message.Target.Partition;
        var renewed = (await store.TakeAsync(home, "wide-worker", Defaults.Lease, token))!;
        var stale = await store.CommitAsync(CommitBatch.Owned(fences, Defaults.Lease, false, [], seen, []), token);
        Require(!stale.Landed && await db.Messages.AllAsync(message => message.Seen == 0, token),
            "one stale epoch refuses all marks in the 1,024-partition batch");
        var current = fences.Select(fence => fence.Partition == home ? new PartitionFence(home, renewed.Epoch, renewed.Position) : fence)
            .ToArray();
        var marked = await store.CommitAsync(CommitBatch.Owned(current, Defaults.Lease, false, [], seen[1..], [seen[0]]), token);
        var messages = await db.Messages.AsNoTracking().ToListAsync(token);
        var epochs = current.ToDictionary(fence => fence.Partition, fence => fence.Epoch);
        Require(marked.Landed && messages.All(message => message.Seen == epochs[message.Partition]) &&
            messages.Single(message => message.Id == seen[0].Id).Trial == epochs[home],
            "the fresh 1,024-partition batch marks each creator with its own epoch");

        await db.Nodes.Where(node => node.Id == "wide-worker")
            .ExecuteUpdateAsync(update => update.SetProperty(node => node.LeaseUntil, 0L), token);
        var takeover = await store.TakeAsync(Enumerable.Range(0, partitions).ToArray(), "wide-successor", Defaults.Lease, token);
        messages = await db.Messages.AsNoTracking().ToListAsync(token);
        Require(takeover.Taken.Count == partitions && takeover.Taken.All(fence => fence.Epoch == epochs[fence.Partition] + 1)
            && await db.Partitions.AllAsync(partition => partition.Died && partition.Owner == "wide-successor", token),
            "a new node takes all 1,024 expired partitions together");
        Require(messages.All(message => message.Attempts == (message.Id == seen[0].Id ? 1 : 0)),
            "the 1,024-partition takeover counts only a matching previous-epoch trial");
        await store.ReleaseAsync(takeover.Taken, token);
    }

    private static async Task CheckFailedCommitRollsBackAsync(string path, Contract.BoundScope scope, bool fenceInBatch, CancellationToken token)
    {
        await InstallAsync(path, LifetimeKind, token);
        var ingress = await SqliteEmbeddedHosting.OpenFoundationAsync(path, LifetimeKind, cancellationToken: token);
        var root = await AdmitStartAsync(ingress, scope, "rollback", token);
        var store = new EfStore(() => OpenDb(path), postgres: false, fenceInBatch);
        await store.PrepareOwnerAsync(token);
        store.BindSqliteWorkerNode();
        var lease = (await store.TakeAsync(0, "rollback", Defaults.Lease, token))!;
        var polled = await store.PollAsync(0, lease.Epoch, TimeSpan.Zero, 2, token);
        var creator = polled.Messages.Single().Message;
        var start = creator.Start!;
        var header = new FoundationHeaderChange(start.Definition, new Dictionary<string, string>());
        var row = new InstanceRow(creator.Target.Id, start.Model, start.Definition, InstanceStatus.Running, WaitingState, 1, null,
            History: start.History, StateVersion: 1, Creation: 1, StartIntent: CreationProtocol.Fingerprint(start, creator.Kind, creator.Payload))
        {
            NextJobGeneration = 0,
            FoundationDispatchHeader = new(scope.Tenant, root.Id, header)
        };
        var turn = new TurnCommit(row.Id, row, null, [creator.InboxKey], [], [], [], [], "[]") { Header = header };
        var batch = new CommitBatch(0, lease.Epoch, lease.Position, Defaults.Lease, false, [turn], [], []);

        await using var db = OpenDb(path);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER refuse_projection BEFORE INSERT ON "elsa_engine_actor_list" BEGIN SELECT RAISE(ABORT, 'projection'); END
            """, token);
        try
        {
            await store.CommitAsync(batch, token);
            throw new InvalidOperationException("The owned commit landed without its projection.");
        }
        catch (Exception error) when (error.GetBaseException() is SqliteException { SqliteErrorCode: 19 })
        {
            Console.WriteLine("ok a refused projection fails the owned commit");
        }

        Require(!await db.Instances.AnyAsync(token) && !await db.Journal.AnyAsync(token) &&
            await db.Messages.AnyAsync(message => message.Id == creator.InboxKey.Id && !message.Done, token),
            "a failed commit rolls back the checkpoint and leaves its creator pending");
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER refuse_projection", token);
        Require((await store.CommitAsync(batch, token)).Landed && await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "elsa_engine_actor_list" WHERE "Tenant" = {scope.Tenant}
                AND "Reference" = {root.Id}) AS "Value"
            """).SingleAsync(token), "the same fenced checkpoint and its projection then commit together");
        await store.ReleaseAsync(0, lease.Epoch, token);
    }

    /// <summary>A host in a process of its own, which another check starts to see how it ends.</summary>
    internal static async Task<int> RunPeerAsync(string mode, string path, bool fenceInBatch)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = budget.Token;
        var recovering = mode == "recover";
        var owner = recovering ? "successor" : "peer";
        var actor = new LifetimeActor(blocks: mode == "stuck");
        var policy = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new LifetimeLog();
        await using var service = Service(path, owner, actor, fenceInBatch, reason => policy.TrySetResult(reason), log,
            mode == "dispose" ? TimeSpan.FromMilliseconds(400) : null);
        if (mode == "refused")
        {
            await RequireRefusedAsync(service, token);
            await ExpectFailureAsync<SqliteHostLockException>(
                () => SqliteEmbeddedHosting.OpenFoundationAsync(path, LifetimeKind, cancellationToken: token),
                "a second process also cannot open ingress while the runtime holds the file");
            return 0;
        }
        if (mode == "start")
        {
            await service.StartAsync(token);
            await service.StopAsync(token);
            return 0;
        }

        var scope = EmbeddedTenant.Bind(LifetimeKind);
        var ingress = await SqliteEmbeddedHosting.OpenFoundationAsync(path, LifetimeKind, cancellationToken: token);
        var admission = await ingress.SendAsync(scope, new Contract.Target.Start(new(LifetimeKind, "slow")), "slow", Contract.Kinds.Start,
            cancellationToken: token);
        Require(admission.Outcome == (recovering ? Contract.AdmissionOutcome.Duplicate : Contract.AdmissionOutcome.Accepted) && admission.Actor is not null,
            "the deadline fixture resolves the admitted Foundation creator");
        var root = admission.Actor!.Value;
        var before = await FenceAsync(path, token);
        var store = new EfStore(() => OpenDb(path), postgres: false, fenceInBatch);
        Require(await store.ReadFirstRootAsync(scope.Tenant, root.Id, token) is null,
            "the creator is still pending before the deadline or takeover attempt");
        await service.StartAsync(token);
        await AwaitEntryAsync(service, actor.SlowEntered.Task, token);
        if (recovering)
        {
            actor.ReleaseSlow.TrySetResult();
            await WaitForRootAsync(store, scope.Tenant, root, 1, token);
            var after = await FenceAsync(path, token);
            Require(after.Owner == owner && after.Epoch > before.Epoch,
                "a fresh shipped host binds the rolled back creator once under a newer fence");
            await service.StopAsync(token);
            return 0;
        }

        var fence = await FenceAsync(path, token);
        try
        {
            if (mode == "fault")
            {
                var disposing = service.DisposeAsync().AsTask();
                await using var db = OpenDb(path);
                await db.Database.ExecuteSqlRawAsync("""
                    UPDATE "elsa_engine_partition" SET "Owner" = 'fence-thief', "Epoch" = "Epoch" + 1
                    """, token);
                await disposing.WaitAsync(token);
                await service.DisposeAsync().AsTask().WaitAsync(token);
                Require(service.LastError is ScopeOwnershipLostException && log.OwnershipErrors == 1 && log.Kills == 0,
                    "disposing after a lost fence records one Error and returns twice without throwing");
            }
            else
            {
                if (mode == "dispose")
                {
                    // Dispose has its own deadline and must kill a stop already under way.
                    var stopping = service.StopAsync(CancellationToken.None);
                    await service.DisposeAsync().AsTask().WaitAsync(token);
                    await stopping.WaitAsync(token);
                }
                else
                {
                    using var deadline = new CancellationTokenSource();
                    var stopping = service.StopAsync(deadline.Token);
                    deadline.Cancel();
                    await RequireCancellationAsync(stopping, deadline.Token, token);
                }
                Require(policy.Task.IsCompleted == (mode == "stuck"),
                    "only a turn that stays blocked past the grace invokes the process policy");
                Require(await FenceAsync(path, token) == fence && fence.Owner == owner && log.Kills == 1 && service.LastError is null,
                    $"the {mode} deadline warns once and leaves its fence to expire");
            }
            Require(await store.ReadFirstRootAsync(scope.Tenant, root.Id, token) is null, "the entered creator stays uncommitted");

            actor.ReleaseSlow.TrySetResult();
            await actor.SlowReturned.Task.WaitAsync(token);
            await RunPeerAsync("refused", path, fenceInBatch, token);
            Require(await store.ReadFirstRootAsync(scope.Tenant, root.Id, token) is null,
                "returning from an abandoned turn leaves its checkpoint unwritten");
        }
        finally { actor.ReleaseSlow.TrySetResult(); }
        return 0;
    }

    private static async Task RunPeerAsync(string mode, string path, bool fenceInBatch, CancellationToken token)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false };
        start.ArgumentList.Add(typeof(SqliteHostLifetimeChecks).Assembly.Location);
        start.ArgumentList.Add("sqlite-host-lifetime-peer");
        start.ArgumentList.Add(mode);
        start.ArgumentList.Add(path);
        start.ArgumentList.Add(fenceInBatch ? "in-batch" : "checked");
        if (mode == "refused" && !OperatingSystem.IsWindows())
            start.Environment["DOTNET_SYSTEM_IO_DISABLEFILELOCKING"] = "1";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the SQLite host probe.");
        try
        {
            await process.WaitForExitAsync(token);
            Require(process.ExitCode == 0, $"the {mode} host probe passes in a separate process");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    private static async Task RequireRefusedAsync(SqliteEmbeddedHostedService service, CancellationToken token)
    {
        try { await service.StartAsync(token).WaitAsync(token); }
        catch (SqliteHostLockException)
        {
            Console.WriteLine("ok a second host is refused while the SQLite file is locked");
            return;
        }
        throw new InvalidOperationException("A second host opened the SQLite file.");
    }

    private static async Task RequireCancellationAsync(Task operation, CancellationToken deadline, CancellationToken token)
    {
        try { await operation.WaitAsync(token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested) { return; }
        throw new InvalidOperationException("The deadline did not cancel the stop.");
    }

    private static async Task<(string? Owner, long Epoch)> FenceAsync(string path, CancellationToken token)
    {
        await using var db = OpenDb(path);
        var row = await db.Partitions.AsNoTracking().SingleAsync(token);
        return (row.Owner, row.Epoch);
    }

    private static async Task<long> LeaseAsync(string path, string owner, CancellationToken token)
    {
        await using var db = OpenDb(path);
        return await db.Nodes.AsNoTracking().Where(n => n.Id == owner).Select(n => n.LeaseUntil).SingleAsync(token);
    }

    private static void Require(bool condition, string witness)
    {
        if (!condition) throw new InvalidOperationException(witness);
        Console.WriteLine($"ok {witness}");
    }

    private sealed class LifetimeLog : ILogger<SqliteEmbeddedHostedService>
    {
        private int _kills, _ownershipErrors;
        internal int Kills => Volatile.Read(ref _kills);
        internal int OwnershipErrors => Volatile.Read(ref _ownershipErrors);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? error, Func<TState, Exception?, string> format)
        {
            if (level == LogLevel.Warning && error is null)
                Interlocked.Increment(ref _kills);
            if (level == LogLevel.Error && error is ScopeOwnershipLostException)
                Interlocked.Increment(ref _ownershipErrors);
        }
    }

    private static SqliteEmbeddedHostedService Service(string path, string node, LifetimeActor actor, bool fenceInBatch,
        Action<string> endProcess, LifetimeLog? log = null, TimeSpan? disposeDeadline = null) =>
        SqliteNode.Over(path, node, actor, endProcess,
            Loops with { DisposeDeadline = disposeDeadline ?? TimeSpan.FromSeconds(15) }, fenceInBatch, log);

    private static async Task InstallAsync(string path, string actorType, CancellationToken token, int partitions = 1)
    {
        await using var db = OpenDb(path, publicEventHost: new(actorType));
        await ProductStore.PrepareAsync(db, token, partitions);
    }

    internal static KernelDb OpenDb(string path, IInterceptor? interceptor = null,
        RootPublicEventHost? publicEventHost = null)
    {
        var builder = new DbContextOptionsBuilder<KernelDb>().UseSqlite(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false
        }.ToString());
        if (interceptor is not null) builder.AddInterceptors(interceptor);
        return KernelDb.ForRoots(builder.Options, publicEventHost);
    }

    private static async Task<Contract.ActorRef> AdmitStartAsync(Contract.IIngress ingress, Contract.BoundScope scope, string id,
        CancellationToken token)
    {
        var start = await ingress.SendAsync(scope, new Contract.Target.Start(new(LifetimeKind, id)), id, Contract.Kinds.Start,
            cancellationToken: token);
        Require(start is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, "the shipped store admits the durable creator");
        return start.Actor!.Value;
    }

    private static async Task ExpectFailureAsync<T>(Func<Task> action, string witness) where T : Exception
    {
        try { await action(); }
        catch (T)
        {
            Require(true, witness);
            return;
        }
        throw new InvalidOperationException(witness);
    }

    private static async Task AwaitEntryAsync(SqliteEmbeddedHostedService service, Task entered, CancellationToken token)
    {
        while (!entered.IsCompleted)
        {
            if (service.LastError is { } error) throw new InvalidOperationException("The Foundation host faulted before entering a turn.", error);
            await Task.WhenAny(entered, Task.Delay(25, token));
            token.ThrowIfCancellationRequested();
        }
        await entered;
    }

    private static async Task WaitForRootAsync(EfStore store, string tenant, Contract.ActorRef actor, long revision, CancellationToken token)
    {
        while ((await store.ReadFirstRootAsync(tenant, actor.Id, token))?.Revision != revision) await Task.Delay(25, token);
    }

    private sealed class LifetimeActor(bool acceptStart = true, bool blocks = false) : Contract.IActorType
    {
        public string Type { get; init; } = LifetimeKind;
        internal TaskCompletionSource SlowEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource SiblingEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource SlowReturned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseSlow { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseSibling { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Turns { get; private set; }

        public bool Withholds(Contract.ActorHeader header) => false;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;

        public async ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            Turns++;
            if (turn.StartSettings is not null)
            {
                if (!acceptStart) throw new InvalidOperationException("The replacement received an extra creator.");
                var sibling = turn.Header.TypeData == "sibling";
                (sibling ? SiblingEntered : SlowEntered).TrySetResult();
                var release = (sibling ? ReleaseSibling : ReleaseSlow).Task;
                if (blocks) release.GetAwaiter().GetResult();
                else await release;
                turn.State = WaitingState;
                if (!sibling) SlowReturned.TrySetResult();
                return;
            }

            if (turn.State == WaitingState && turn.Inbox is [{ Kind: "advance" }])
            {
                turn.State = AdvancedState;
                turn.Record(new { Step = "advanced" });
                return;
            }
            if (turn.State != AdvancedState || turn.Inbox is not [{ Kind: "complete" }])
                throw new InvalidOperationException("The continuation needs the previous Foundation checkpoint.");
            turn.End(Contract.ActorStatus.Finished);
        }

        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token) => throw new NotSupportedException();
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => throw new NotSupportedException();
    }
}
