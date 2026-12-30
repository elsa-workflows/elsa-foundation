using System.Collections.Concurrent;
using Elsa.Actors.Persistence.Conformance.Jobs;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Contract = Elsa.Actors.Core;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

internal static class RunningJobs
{
    /// <summary>Runs the jobs of an owner that the check itself drives, until the returned handle is disposed.</summary>
    internal static IAsyncDisposable Run(EfStore store, Worker owner, ActorAdapter adapter, string tenant, Contract.IActorType actor, int partitions = 1) =>
        new Running(store, owner, adapter, CheckJobWorkers.For(tenant, actor), partitions);

    private sealed class Running : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentQueue<Exception> _errors = new();
        private readonly Task _loop;

        internal Running(EfStore store, Worker owner, ActorAdapter adapter, JobWorkers workers, int partitions)
        {
            var results = new QualifiedWorkerResults();
            results.Attach(store, new(owner), new Watchdog(TimeSpan.FromSeconds(20),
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
