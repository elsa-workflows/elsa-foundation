using Contract = Elsa.Actors.Core;

namespace Elsa.Actors.Persistence.Conformance.Jobs;

internal static class CheckJobWorkers
{
    internal static JobWorkers For(string tenant, params Contract.IActorType[] actors) =>
        new([tenant], stateForActorType: null, (dispatch, _) => ValueTask.FromResult<JobRoute?>(
            actors.SingleOrDefault(actor => actor.Type == dispatch.Model) is { } actor ? new JobRoute(actor) : null),
            jobsPerHost: 2, jobsPerWorkflow: 2);

    /// <summary>Asks <paramref name="eligible"/> before each job whether the actor may run it.</summary>
    internal static JobWorkers For(string tenant, Contract.IActorType actor, Func<QueuedWorkerDispatch, CancellationToken, ValueTask<bool>> eligible,
        TimeSpan? workerLease = null, int jobsPerHost = 2, int jobsPerWorkflow = 2, int? firstPartition = null) =>
        new([tenant], stateForActorType: null, async (dispatch, token) => await eligible(dispatch, token) ? new JobRoute(actor) : null,
            jobsPerHost, jobsPerWorkflow, workerLease) { FirstPartition = firstPartition };
}
