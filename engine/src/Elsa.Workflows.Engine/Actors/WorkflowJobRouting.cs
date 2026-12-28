using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>Checks the origin of detached work and the current owner of a schedule before a worker takes the job.</summary>
internal sealed class WorkflowJobRouting(IJobHandlers handlers, string scheduleType, WorkflowJobRouting.MatchesSchedule matchesSchedule)
{
    internal delegate ValueTask<bool> MatchesSchedule(WorkerJobIdentity job, ActorRef actor, JobSchedule schedule, CancellationToken token);

    internal static JobWorkers CreateWorkers(JobWorkerSettings settings, string scheduleType, MatchesSchedule matchesSchedule)
    {
        if (settings.Tenants.Count == 0) throw new ArgumentException("A host runs the jobs of at least one tenant.", nameof(settings));
        var routing = new WorkflowJobRouting(settings.Handlers, scheduleType, matchesSchedule);
        return new(settings.Tenants.Select(scope => scope.Tenant).ToArray(), scheduleType, routing.FindAsync,
            settings.JobsPerHost, settings.JobsPerWorkflow, queueChanged: settings.QueueChanged, offer: settings.Offer,
            pools: settings.Pools, otherPools: settings.OtherPools)
            { CarriesWorkForItsStarter = settings.Handlers.CarriesWorkForItsStarter };
    }

    internal async ValueTask<JobRoute?> FindAsync(QueuedWorkerDispatch dispatch, CancellationToken token)
    {
        var (job, binding) = (dispatch.Queued.Job, dispatch.Binding);
        // Only a carrier has a stored origin pointing to the actor that started it.
        if ((dispatch.DetachedOrigin is not null) != handlers.CarriesWorkForItsStarter(dispatch.Model, binding.TypeData)) return null;
        var waiting = new WaitingJob(job.Tenant, dispatch.Model, new(binding.Reference), job.Key, binding.TypeData,
            dispatch.Arguments, dispatch.Deadline, dispatch.ActorState);
        if (await handlers.FindAsync(waiting, token) is not { } handler) return null;
        if (dispatch.Model == scheduleType &&
            (handler.Schedule is not { } schedule || !await matchesSchedule(job, waiting.Actor, schedule, token))) return null;
        return new JobRoute(handler.Actor, handler.Name);
    }
}
