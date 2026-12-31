using System.Collections.Concurrent;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Actors.Nodes;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static partial class WorkerPickupRouteChecks
{
    internal static async Task<int> RunHeldReadsAsync()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = budget.Token;
        var folder = Directory.CreateTempSubdirectory(Kind);
        try
        {
            var path = await SqliteEmbeddedHosting.InstallShippedFileAsync(Path.Combine(folder.FullName, "pickup.db"),
                token,
                new RootPublicEventHost(Kind), ProductStore.MigrateSqliteAsync);
            var scope = Elsa.Actors.Testing.ContractScopes.Bind("default");
            var requests = SqliteEmbeddedHosting.CreateRequests(path, Kind, Kind, protectRootStart: Protect);
            var starts = requests.BindProtectedRootStarts(scope);
            var reads = SqliteEmbeddedHosting.CreateFoundationReads(path);
            var actor = new Probe();
            using var first = new HeldRead();
            using var second = new HeldRead();
            var firstVisits = 0;
            var givenBack = new ConcurrentDictionary<string, bool>();
            var nextRoute = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var errors = new ConcurrentQueue<Exception>();
            var pickup = RoutedJob.For(scope.Tenant, actor, RouteAsync);
            await using var runtime = await SqliteEmbeddedHosting.StartFoundationAsync(path, Kind, actor,
                message => throw new InvalidOperationException(message),
                new LoopOptions { PollInterval = TimeSpan.FromMilliseconds(100) }, token, errors.Enqueue, requests,
                jobWorkers: pickup);

            try
            {
                await VerifyCancellationAsync();
                return 0;
            }
            finally
            {
                first.Release.TrySetResult();
                second.Release.TrySetResult();
            }

            async Task VerifyCancellationAsync()
            {
                var pair = await StartAsync("pair");
                await first.Opened.Task.WaitAsync(token);
                await actor.AppliedB.Task.WaitAsync(TimeSpan.FromSeconds(6), token);
                Check(actor.Entries == 1 && !first.Exited.Task.IsCompleted &&
                    await ReadAsync(pair, 0) is { Number: 0, Slot: null, EnteredAt: null },
                    "B settles through the protected host while the exact cold read for A remains open and ungranted");

                var held = await StartAsync("held-read");
                await second.Opened.Task.WaitAsync(token);
                first.Cancel.Cancel();
                await first.Cancelled.Task.WaitAsync(token);
                var next = await StartAsync("next-read");
                while (await ReadAsync(next, 0) is { Number: < 0 }) await Task.Delay(20, token);
                // Observe several pickup polls with both underlying reads held, even though A has observed cancellation.
                await Task.WhenAny(nextRoute.Task, Task.Delay(350, token));
                Check(!nextRoute.Task.IsCompleted && !first.Exited.Task.IsCompleted && !second.Exited.Task.IsCompleted &&
                    await ReadAsync(next, 0) is { Number: 0, Slot: null },
                    "cancelling a cold read does not release its slot while the physical read still owns its scope");

                first.Release.TrySetResult();
                await first.Exited.Task.WaitAsync(token);
                Check(await nextRoute.Task.WaitAsync(token), "the next route enters only after the cancelled read and its scope exit");
                await actor.AppliedA.Task.WaitAsync(token);
                await FinishedAsync(pair);
                await FinishedAsync(next);
                Check(Volatile.Read(ref firstVisits) >= 2 && actor.Entries == 3 &&
                    await ReadAsync(pair, 0) is { SettledAtFirstAttempt: true } && await ReadAsync(pair, 1) is { SettledAtFirstAttempt: true },
                    "A is checked cold again and both exact siblings settle once on their first attempts");

                await runtime.StopAsync(token);
                await second.Cancelled.Task.WaitAsync(token);
                Check(!second.Exited.Task.IsCompleted && await ReadAsync(held, 0) is { Number: 0, Slot: null, EnteredAt: null },
                    "host stop returns while a cancelled physical read still owns its scope and has no grant");
                second.Release.TrySetResult();
                await second.Exited.Task.WaitAsync(token);
                Check(actor.Entries == 3 && errors.IsEmpty && await ReadAsync(held, 0) is { Number: 0, Slot: null, EnteredAt: null },
                    "a late positive read after stop grants nothing and leaves the original protected row unassigned");
            }

            async Task<ActorCore.ActorRef> StartAsync(string data)
            {
                var result = await starts.StartAsync(data, Spec(data), token);
                Check(result is { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: not null }, "the job uses protected root admission");
                return result.Actor!.Value;
            }

            async ValueTask<bool> RouteAsync(RoutedJob dispatch, CancellationToken stop)
            {
                var job = dispatch;
                // The host starts a job with the save that creates it. Without a route it gives the job back, and the pickup finds it.
                if (givenBack.TryAdd(job.Key, true)) return false;
                HeldRead? hold = job.Key switch
                {
                    "a" when Interlocked.Increment(ref firstVisits) == 1 => first,
                    "held-read" => second,
                    _ => null
                };
                if (job.Key == "b") await first.Opened.Task.WaitAsync(stop);
                if (job.Key == "next-read") nextRoute.TrySetResult(first.Exited.Task.IsCompletedSuccessfully);
                using var observed = CancellationTokenSource.CreateLinkedTokenSource(stop, hold?.Cancel.Token ?? CancellationToken.None);
                using var registration = observed.Token.Register(() => hold?.Cancelled.TrySetResult());
                try
                {
                    // Each cold check holds a separate physical connection and reader for its exact admitted assignment.
                    // The held variant intentionally does not let cancellation finish the underlying read.
                    var lease = await ReadLeaseAsync(path, scope.Tenant, new(dispatch.Reference), job.Generation, token,
                        hold is null ? null : hold.WaitAsync);
                    return hold?.Cancel.IsCancellationRequested != true && lease is { Number: 0, Slot: null, EnteredAt: null };
                }
                finally { hold?.Exited.TrySetResult(); }
            }

            Task<LeaseSnapshot> ReadAsync(ActorCore.ActorRef target, long generation) =>
                ReadLeaseAsync(path, scope.Tenant, target, generation, token);

            async Task FinishedAsync(ActorCore.ActorRef target)
            {
                while ((await reads.GetAsync(scope, target, token))?.Header.Status != ActorCore.ActorStatus.Finished)
                    await Task.Delay(20, token);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    private sealed class HeldRead : IDisposable
    {
        internal CancellationTokenSource Cancel { get; } = new();
        internal TaskCompletionSource Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Exited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task WaitAsync()
        {
            Opened.TrySetResult();
            return Release.Task;
        }

        public void Dispose() => Cancel.Dispose();
    }
}
