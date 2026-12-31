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
            var job = Job(1, key);
            var turn = new TurnOutcome(job.Actor)
            {
                Row = new(job.Actor, Model, "", InstanceStatus.Running, "{}", 1, null, Creation: job.Creation)
                    { FoundationDispatchHeader = new(Tenant, Binding.Reference, new("", new Dictionary<string, string>())) }
            };
            turn.Sent.Add(new Message("job-" + key, InstanceRef.In(job.Partition, job.Actor), Kinds.Job, Json.Write(new JobTicket(Model, key, null, Deadline)))
                { JobGeneration = job.Generation }.WithInboxScope(1));
            while (true)
            {
                if (starter.Reserve(turn) is [var start]) return start;
                await Task.Delay(10, token);
            }
        }
    }
}
