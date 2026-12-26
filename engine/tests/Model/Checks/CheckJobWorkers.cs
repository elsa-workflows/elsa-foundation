using System.Collections.Concurrent;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.PostgreSql;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>Gives a check the job workers that every host has, for the actors under test.</summary>
internal static class CheckJobWorkers
{
    internal static JobWorkers For(string tenant, params Contract.IActorType[] actors) =>
        new([tenant], scheduleType: null, (dispatch, _) => ValueTask.FromResult(actors.SingleOrDefault(actor => actor.Type == dispatch.Model) is { } actor ? new JobHandler(actor) : null),
            jobsPerHost: 2, jobsPerWorkflow: 2);

    /// <summary>Asks <paramref name="eligible"/> before each job whether the actor may run it.</summary>
    internal static JobWorkers For(string tenant, Contract.IActorType actor, Func<QueuedWorkerDispatch, CancellationToken, ValueTask<bool>> eligible,
        TimeSpan? workerLease = null, int jobsPerHost = 2, int jobsPerWorkflow = 2, int? firstPartition = null) =>
        new([tenant], scheduleType: null, async (dispatch, token) => await eligible(dispatch, token) ? new JobHandler(actor) : null,
            jobsPerHost, jobsPerWorkflow, workerLease) { FirstPartition = firstPartition };

    internal static SqliteEmbeddedHostedService WithJobs(this SqliteEmbeddedHostedService host, string tenant, params Contract.IActorType[] actors)
    {
        host.JobWorkers = For(tenant, actors);
        return host;
    }

    internal static PostgresPreviewHostedService WithJobs(this PostgresPreviewHostedService host, string tenant, params Contract.IActorType[] actors)
    {
        host.JobWorkers = For(tenant, actors);
        return host;
    }

    /// <summary>Runs the jobs of an owner that the check itself drives, until the returned handle is disposed.</summary>
    internal static IAsyncDisposable Run(EfStore store, Worker owner, ActorAdapter adapter, string tenant, Contract.IActorType actor, int partitions = 1) =>
        new Running(store, owner, adapter, For(tenant, actor), partitions);

    private sealed class Running : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentQueue<Exception> _errors = new();
        private readonly Task _loop;

        internal Running(EfStore store, Worker owner, ActorAdapter adapter, JobWorkers workers, int partitions)
        {
            var results = new QualifiedWorkerResults();
            results.Attach(store, owner, new Watchdog(TimeSpan.FromSeconds(20),
                message => _errors.Enqueue(new InvalidOperationException(message))), _ => { });
            _loop = workers.RunAsync(store.WorkerJobs, adapter, results.AcceptStagedAsync, partitions, owner.Holds,
                () => _stop.IsCancellationRequested, _errors.Enqueue, TimeSpan.FromMilliseconds(100), _stop.Token);
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _loop;
            _stop.Dispose();
            if (!_errors.IsEmpty) throw new AggregateException(_errors);
        }
    }
}
