using System.Diagnostics;
using Elsa.Actors.Jobs;

namespace Elsa.Actors.Durable;

// The jobs that the owners of this host create, and that this host runs at once when it has room.
internal sealed partial class JobWorkers
{
    internal JobStarter OwnJobs => new(ReserveOwnJobs, StartOwnJob, WithdrawOwnJob);

    // Jobs that wait for a slot of the host go first. Work that a workflow does for its starter shares the starter's limit with workflows of
    // other owners, so it always waits for a worker.
    private IReadOnlyList<JobStart> ReserveOwnJobs(TurnOutcome turn)
    {
        if (offer is not null || Volatile.Read(ref _host) is null || turn is not { OpensPark: false, Delete: false } ||
            turn.Row is not { Status: InstanceStatus.Running, Suspended: false, Retired: false, Creation: 1, FoundationDispatchHeader.Tenant: var tenant } row ||
            CarriesWorkForItsStarter(row.Model, row.Definition)) return [];

        List<JobStart> starts = [];
        foreach (var message in turn.Sent)
        {
            if (message is not { Kind: Kinds.Job, InboxScope: > 0 } || turn.Volatile.Contains(message.InboxKey)) continue;
            if (starts.Count == _jobsPerWorkflow || _closing.IsCancellationRequested || hostStopping.IsCancellationRequested) break;
            var ticket = message.Read<JobTicket>();
            var pool = ticket.Pool ?? JobPool.Default;
            if (!_reservations.TryGetValue(new(tenant, pool), out var reservations)) continue;
            if (!reservations.Wait(0)) continue;
            if (!_slots.Wait(0))
            {
                reservations.Release();
                break;
            }
            starts.Add(new(new(tenant, message.Target.Partition, row.Id, row.Creation, ticket.Key, message.JobGeneration), pool, _worker,
                Guid.NewGuid().ToString("N"), _workerLease, _jobsPerWorkflow));
        }
        return starts;
    }

    private void WithdrawOwnJob(JobStart start)
    {
        EndReservation(start);
        _slots.Release();
    }

    private void EndReservation(JobStart start) => _reservations[new(start.Job.Tenant, start.Pool)].Release();

    private void StartOwnJob(JobStart start, StartedJob? started)
    {
        EndReservation(start);
        // Without a host the lease ends the attempt, as when a worker is lost.
        if (Volatile.Read(ref _host) is not { } host || !host.Started.TryRun(() => RunAsync(host, start, started))) _slots.Release();
    }

    private async Task RunAsync(Host host, JobStart start, StartedJob? started)
    {
        // A closing host starts no more jobs.
        using var starting = CancellationTokenSource.CreateLinkedTokenSource(host.Stop, _closing.Token, hostStopping);
        var isRunning = new OneTimeClaim();
        try
        {
            // The store's clock was read after the reservation, so counting from there ends the lease early rather than late.
            var clockReadAfter = start.ReservedAt;
            // The commit does not report the state of the actor.
            if (started is null || started.Work?.Dispatch.Model == stateForActorType)
            {
                clockReadAfter = Stopwatch.GetTimestamp();
                started = await host.Store.ReadStartedWorkerJobAsync(start, stateForActorType, starting.Token);
            }
            if (started is null)
            {
                isRunning.TryTake();
                SignalWaiting(start.Job.Partition);
                return;
            }
            if (started.Work is not var (dispatch, entry) || await FindAsync(dispatch, starting.Token) is not { } handler) return;
            var now = started.Now + (long)Stopwatch.GetElapsedTime(clockReadAfter).TotalMilliseconds;
            await ExecuteAsync(host, dispatch, started.Grant, handler.Actor, _abandoned.Token, new EnteredWork(entry, now, isRunning));
        }
        catch (OperationCanceledException) when (starting.IsCancellationRequested) { }
        catch (Exception error) { host.ReportError(error); }
        finally
        {
            if (isRunning.TryTake()) await ReturnAsync(host, start);
            _slots.Release();
        }
    }

    // The commit has counted this attempt. That has to be undone when the code didn't run, or the job could end as lost without ever running.
    private async Task ReturnAsync(Host host, JobStart start)
    {
        using var limit = new CancellationTokenSource(start.Lease);
        using var stopping = host.Stop.UnsafeRegister(static limit => ((CancellationTokenSource)limit!).CancelAfter(AbandonGrace), limit);
        while (true)
        {
            try
            {
                if (await host.Store.TryReturnStartedWorkerJobAsync(start, limit.Token)) SignalWaiting(start.Job.Partition);
                return;
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested) { return; }
            catch (Exception error) { host.ReportError(error); }
            try { await Task.Delay(TimeSpan.FromMilliseconds(250), limit.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>A job that its commit has already entered.</summary>
    /// <param name="Now">The time on the store's clock.</param>
    /// <param name="IsRunning">Taken by the job's code when it starts, or by whoever gives the job back because its code will not start.</param>
    private sealed record EnteredWork(WorkerEntry Entry, long Now, OneTimeClaim IsRunning);

    /// <summary>Lets exactly one caller go on.</summary>
    private sealed class OneTimeClaim
    {
        private int _taken;

        internal bool IsTaken => Volatile.Read(ref _taken) != 0;

        internal bool TryTake() => Interlocked.Exchange(ref _taken, 1) == 0;
    }

    /// <summary>Tasks that end before their owner does.</summary>
    private sealed class RunningTasks
    {
        private readonly HashSet<Task> _tasks = [];
        private bool _closed;

        internal bool TryRun(Func<Task> work)
        {
            lock (_tasks)
            {
                if (_closed) return false;
                var task = Task.Run(work);
                _tasks.Add(task);
                task.ContinueWith(done => { lock (_tasks) _tasks.Remove(done); }, TaskScheduler.Default);
                return true;
            }
        }

        internal Task CloseAsync()
        {
            lock (_tasks)
            {
                _closed = true;
                return Task.WhenAll(_tasks);
            }
        }
    }
}
