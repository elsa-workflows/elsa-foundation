using System.Collections.Concurrent;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Sqlite;
using Kernel.Runtime.Hosting;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

internal static partial class WorkerPickupRouteChecks
{
    private static readonly string[] RefillKeys = ["a", "b", "c", "d", "e"];

    internal static async Task<int> RunHeldReadsAsync(bool fenceInBatch, bool refill = false)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = budget.Token;
        var folder = Directory.CreateTempSubdirectory(Kind);
        try
        {
            var path = await SqliteEmbeddedHosting.InstallShippedFileAsync(Path.Combine(folder.FullName, "pickup.db"),
                token, Format, new RootPublicEventHost(Kind, true));
            var scope = Elsa.ActorFoundation.TestSupport.ContractScopes.Bind("default");
            var requests = SqliteEmbeddedHosting.CreateRequests(path, Kind, Kind, qualificationFormat: Format, protectRootStart: Protect);
            var starts = requests.BindProtectedRootStarts(scope);
            var reads = SqliteEmbeddedHosting.CreateFoundationReads(path, qualificationFormat: Format);
            var actor = new Probe();
            using var first = new HeldRead();
            using var second = new HeldRead();
            using var revisited = new HeldRead();
            using var nextReader = new HeldRead();
            using var releaseB = new ManualResetEventSlim();
            using var releaseC = new ManualResetEventSlim();
            var enteredB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var enteredC = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (refill)
                actor.Callback = (job, stop) =>
                {
                    if (job.Key == "b")
                    {
                        enteredB.TrySetResult();
                        releaseB.Wait(stop);
                    }
                    else if (job.Key == "c")
                    {
                        enteredC.TrySetResult();
                        releaseC.Wait(stop);
                    }
                    return job.Key;
                };
            var firstVisits = 0;
            var nextRoute = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var errors = new ConcurrentQueue<Exception>();
            var pickup = new QualifiedWorkerPickup(scope.Tenant, RouteAsync);
            await using var runtime = await SqliteEmbeddedHosting.StartFoundationAsync(path, Kind, actor,
                message => throw new InvalidOperationException(message),
                new LoopOptions { PollInterval = TimeSpan.FromMilliseconds(100) }, fenceInBatch, token, errors.Enqueue, requests,
                workerPickup: pickup);

            try
            {
                if (refill) await VerifyRefillAsync();
                else await VerifyCancellationAsync();
                return 0;
            }
            finally
            {
                first.Release.TrySetResult();
                second.Release.TrySetResult();
                revisited.Release.TrySetResult();
                nextReader.Release.TrySetResult();
                releaseB.Set();
                releaseC.Set();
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
                    "cancelling a cold read does not release its lookup permit while the physical read still owns its scope");

                first.Release.TrySetResult();
                await first.Exited.Task.WaitAsync(token);
                Check(await nextRoute.Task.WaitAsync(token), "the next route enters only after the cancelled read and its scope exit");
                await actor.AppliedA.Task.WaitAsync(token);
                await FinishedAsync(pair);
                await FinishedAsync(next);
                Check(Volatile.Read(ref firstVisits) >= 2 && actor.Entries == 3 &&
                    await ReadAsync(pair, 0) is { Number: 1, Slot: null } && await ReadAsync(pair, 1) is { Number: 1, Slot: null },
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

            async Task VerifyRefillAsync()
            {
                var run = await StartAsync("refill");
                await Task.WhenAll(first.Opened.Task, enteredB.Task, enteredC.Task).WaitAsync(token);
                Check(!second.Opened.Task.IsCompleted && actor.Entries == 2,
                    "B and C fill the execution slots while A's eligibility reader remains open");

                releaseB.Set();
                await actor.AppliedB.Task.WaitAsync(token);
                await second.Opened.Task.WaitAsync(token);
                first.Release.TrySetResult();
                await revisited.Opened.Task.WaitAsync(token);

                await Task.WhenAny(nextReader.Opened.Task, Task.Delay(600, token));
                Check(!second.Exited.Task.IsCompleted && !revisited.Exited.Task.IsCompleted &&
                    !nextReader.Opened.Task.IsCompleted && await ReadAsync(run, 4) is { Number: 0, Slot: null, EnteredAt: null },
                    "E cannot open a third physical reader while D and the rechecked A still hold both permits");

                revisited.Release.TrySetResult();
                second.Release.TrySetResult();
                releaseC.Set();
                await nextReader.Opened.Task.WaitAsync(token);
                nextReader.Release.TrySetResult();
                await FinishedAsync(run);
                Check(actor.Entries == RefillKeys.Length && errors.IsEmpty,
                    "all five callbacks settle without a second execution");
                for (var generation = 0; generation < RefillKeys.Length; generation++)
                    Check(await ReadAsync(run, generation) is { Number: 1, Slot: null },
                        $"the settled {RefillKeys[generation]} receipt records only its first attempt");
            }

            async Task<Contract.ActorRef> StartAsync(string data)
            {
                var result = await starts.StartAsync(data, Spec(data), token);
                Check(result is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, "the job uses protected root admission");
                return result.Actor!.Value;
            }

            async ValueTask<bool> RouteAsync(QueuedWorkerDispatch dispatch, CancellationToken stop)
            {
                var job = dispatch.Queued.Job;
                HeldRead? hold = job.Key switch
                {
                    "a" when Interlocked.Increment(ref firstVisits) == 1 => first,
                    "a" when refill => revisited,
                    "held-read" or "d" => second,
                    "e" when refill => nextReader,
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
                    var lease = await ReadLeaseAsync(path, scope.Tenant, new(dispatch.Binding.Reference), job.Generation, token,
                        hold is null ? null : hold.WaitAsync);
                    return hold?.Cancel.IsCancellationRequested != true && lease is { Number: 0, Slot: null, EnteredAt: null };
                }
                finally { hold?.Exited.TrySetResult(); }
            }

            Task<LeaseSnapshot> ReadAsync(Contract.ActorRef target, long generation) =>
                ReadLeaseAsync(path, scope.Tenant, target, generation, token);

            async Task FinishedAsync(Contract.ActorRef target)
            {
                while ((await reads.GetAsync(scope, target, token))?.Header.Status != Contract.ActorStatus.Finished)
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
