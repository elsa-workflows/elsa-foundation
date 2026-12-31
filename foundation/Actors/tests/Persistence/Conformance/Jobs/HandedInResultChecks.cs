using System.Reflection;

namespace Elsa.Actors.Persistence.Conformance.Jobs;

public static partial class WorkerStagedWakeChecks
{
    /// <summary>A worker stores its result unless the owner in its host has soon taken it from memory.</summary>
    private static async Task VerifyHandedInResultsAsync()
    {
        Check(await StoresAsync(_ => Task.FromResult(true), stores: false) == 0, "a result that the workflow takes from memory is not stored");
        Check(await StoresAsync(_ => Task.FromResult(false)) == 1, "a result that the workflow doesn't take from memory is stored");
        Check(await StoresAsync(_ => new TaskCompletionSource<bool>().Task) == 1, "a result is stored when the workflow keeps it waiting");
        Check(await StoresAsync(workers =>
        {
            _ = workers.DrainAsync(TimeSpan.Zero, CancellationToken.None);
            return new TaskCompletionSource<bool>().Task;
        }) == 1, "a stopping host stores a result");
    }

    /// <summary>Runs one job, and counts how often its result is stored.</summary>
    private static async Task<int> StoresAsync(Func<JobWorkers, Task<bool>> handIn, bool stores = true)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        var store = new Store();
        store.ReleaseScan.TrySetResult();
        var recording = DispatchProxy.Create<IWorkerJobStore, RecordingStore>();
        var database = (RecordingStore)(object)recording;
        database.Inner = store;
        var offered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actor = new Actor();
        var adapter = new ActorAdapter(new Headers(), actor, store.WorkerIssuer, key => key);
        var workers = CheckJobWorkers.For(Tenant, actor, (_, _) => ValueTask.FromResult(true), firstPartition: Local.Partition);
        var loop = workers.RunAsync(recording, adapter, store.AcceptAsync, TailScope + 1, _ => true, () => stop.IsCancellationRequested, _ => { },
            TimeSpan.FromMinutes(1), stop.Token, (grant, _, _) =>
            {
                if (grant.Job != Local) return Task.FromResult(true);
                offered.TrySetResult();
                return handIn(workers);
            });
        await offered.Task.WaitAsync(budget.Token);
        if (stores) await database.Stored.Task.WaitAsync(budget.Token);
        else await Task.Delay(TimeSpan.FromMilliseconds(400), budget.Token);
        stop.Cancel();
        await loop;
        return database.Stores;
    }

    /// <summary>Counts the results that are stored, and keeps none.</summary>
    public class RecordingStore : DispatchProxy
    {
        private int _stores;
        internal IWorkerJobStore Inner { get; set; } = null!;
        internal int Stores => Volatile.Read(ref _stores);
        internal TaskCompletionSource Stored { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != nameof(IWorkerJobStore.StageWorkerCompletionAsync)) return method.Invoke(Inner, args);
            Interlocked.Increment(ref _stores);
            Stored.TrySetResult();
            return Task.FromResult(StageWorkerCompletion.Staged);
        }
    }
}
