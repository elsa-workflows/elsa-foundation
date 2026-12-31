using System.Collections.Concurrent;
using Elsa.Actors.Jobs;

namespace Elsa.Actors.Persistence.Conformance.Jobs;

// A host with one slot, so that every check also proves that the check before it gave the slot back.
public static partial class WorkerStagedWakeChecks
{
    private static async Task VerifyOwnJobsAsync()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = stop.Token;
        var store = new SaturatedStore();
        store.ReleaseStartup.TrySetResult();
        store.CompleteC.TrySetResult();
        var actor = new Actor(store.InvokeAsync);
        var adapter = new ActorAdapter(new Headers(), actor, store.WorkerIssuer, key => key);
        var errors = new ConcurrentQueue<Exception>();
        var lookupHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pump = new JobWorkers([Tenant], stateForActorType: "with-state", FindAsync, jobsPerHost: 1, jobsPerWorkflow: 1);
        var loop = pump.RunAsync(store, adapter, store.AcceptAsync, 8, store.Owns, () => stop.IsCancellationRequested,
            errors.Enqueue, TimeSpan.FromMinutes(1), token);
        var starter = pump.OwnJobs;
        try
        {
            await store.StartupScan.Task.WaitAsync(token);

            starter.Withdraw(await ReserveAsync("withdrawn"));

            starter.Start(await ReserveAsync("c"), null);
            await store.AppliedC.Task.WaitAsync(token);
            Check(actor.Entries == 1 && store.Reads(1) == 0 && store.Returned.IsEmpty, "an own job runs once without a search for it");

            var told = await ReserveAsync("told");
            starter.Start(told, store.Started(told, Model));
            var withState = await ReserveAsync("told-without-state");
            starter.Start(withState, store.Started(withState, "with-state"));

            var elsewhere = await ReserveAsync("given-elsewhere");
            Check(actor.Entries == 3 && store.StartedReads.ToArray() is ["c", "told-without-state"],
                "a job that the commit reported runs without a read, unless its code needs the state of the workflow");
            starter.Start(elsewhere, null);
            var next = await ReserveAsync("unreadable");
            Check(store.Returned.IsEmpty, "a job that the commit did not give to the host is not given back");

            starter.Start(next, null);
            starter.Start(await ReserveAsync("broken-lookup"), null);
            starter.Start(await ReserveAsync("held-lookup"), null);
            await lookupHeld.Task.WaitAsync(token);
            Check(await pump.DrainAsync(TimeSpan.FromSeconds(5), token) == 0, "a closing host does not wait for the lookup of a job");
            Check(actor.Entries == 3 && store.Returned.ToArray() is ["unreadable", "broken-lookup", "held-lookup"] && errors.Count == 2,
                "a job whose code did not run is given back without a counted attempt");
        }
        finally
        {
            stop.Cancel();
            await loop;
        }

        async ValueTask<JobRoute?> FindAsync(QueuedWorkerDispatch dispatch, CancellationToken lookup)
        {
            if (dispatch.Queued.Job.Key == "broken-lookup") throw new IOException("The code cannot be found at the moment.");
            if (dispatch.Queued.Job.Key == "held-lookup")
            {
                lookupHeld.TrySetResult();
                await Task.Delay(Timeout.Infinite, lookup);
            }
            return new(actor);
        }

        // The slot comes back shortly after the end of the job before.
        async Task<JobStart> ReserveAsync(string key)
        {
            while (true)
            {
                if (Reserve(starter, key) is [var start]) return start;
                await Task.Delay(10, token);
            }
        }
    }

    private static async Task VerifyReservationsPerPoolAsync()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var store = new SaturatedStore();
        store.ReleaseStartup.TrySetResult();
        var pump = new JobWorkers([Tenant], null, (_, _) => throw new ConformanceException("no job runs"), jobsPerHost: 4, jobsPerWorkflow: 2,
            pools: [JobPool.Default, "batch"]);
        var loop = pump.RunAsync(store, new ActorAdapter(new Headers(), new Actor(store.InvokeAsync), store.WorkerIssuer, key => key), store.AcceptAsync, 8,
            store.Owns, () => stop.IsCancellationRequested, _ => { }, TimeSpan.FromMinutes(1), stop.Token);
        var starter = pump.OwnJobs;
        try
        {
            await store.StartupScan.Task.WaitAsync(stop.Token);
            JobStart[] kept = [.. Reserve(starter, "first", "batch"), .. Reserve(starter, "second", "batch")];
            Check(kept.Length == 2 && Reserve(starter, "third", "batch") is [] &&
                Reserve(starter, ("fourth", "batch"), ("interactive", null)) is [{ Pool: JobPool.Default }],
                "commits with jobs for one pool keep no more than its part of the slots, so that another pool still has some");
            starter.Withdraw(kept[0]);
            Check(Reserve(starter, "third", "batch") is [_], "a job that was not created makes room for another");
        }
        finally
        {
            stop.Cancel();
            await loop;
        }
    }

    private static IReadOnlyList<JobStart> Reserve(JobStarter starter, string key, string? pool = null) => Reserve(starter, (key, pool));

    private static IReadOnlyList<JobStart> Reserve(JobStarter starter, params (string Key, string? Pool)[] asked)
    {
        var (actor, creation) = (Job(1, "").Actor, Job(1, "").Creation);
        var turn = new TurnOutcome(actor)
        {
            Row = new(actor, Model, "", InstanceStatus.Running, "{}", 1, null, Creation: creation)
                { FoundationDispatchHeader = new(Tenant, Binding.Reference, new("", new Dictionary<string, string>())) }
        };
        foreach (var (key, pool) in asked)
        {
            var job = Job(1, key);
            turn.Sent.Add(new Message("job-" + key, InstanceRef.In(job.Partition, job.Actor), Kinds.Job,
                Json.Write(new JobTicket(Model, key, null, Deadline) { Pool = pool })) { JobGeneration = job.Generation }.WithInboxScope(1));
        }
        return starter.Reserve(turn);
    }
}
