using Elsa.Actors.Durable;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>Checks the origin of detached work and the current owner of a schedule before a worker takes the job.</summary>
internal sealed class WorkflowJobRouting(IJobHandlers handlers, string scheduleType, WorkflowJobRouting.MatchesSchedule matchesSchedule)
{
    internal delegate ValueTask<bool> MatchesSchedule(JobSource job, ActorRef actor, JobSchedule schedule, CancellationToken token);

    internal static ActorJobHost CreateWorkers(JobWorkerSettings settings, string scheduleType, MatchesSchedule matchesSchedule)
    {
        if (settings.Tenants.Count == 0) throw new ArgumentException("A host runs the jobs of at least one tenant.", nameof(settings));
        var routing = new WorkflowJobRouting(settings.Handlers, scheduleType, matchesSchedule);
        return new(settings.Tenants.Select(scope => scope.Tenant).ToArray(), scheduleType, routing.FindAsync,
            settings.JobsPerHost, settings.JobsPerWorkflow, settings.Handlers.CarriesWorkForItsStarter, queueChanged: settings.QueueChanged, offer: settings.Offer,
            pools: settings.Pools, otherPools: settings.OtherPools, hostStopping: settings.HostStopping,
            poolsByGroup: settings.PoolsByGroup);
    }

    internal async ValueTask<JobRoute?> FindAsync(JobCandidate job, CancellationToken token)
    {
        // Only a carrier has a stored origin pointing to the actor that started it.
        if (job.Detached != handlers.CarriesWorkForItsStarter(job.ActorType, job.TypeData)) return null;
        var waiting = new WaitingJob(job.Source.Tenant, job.ActorType, job.Reference, job.Key, job.TypeData,
            job.Arguments, job.Deadline, job.ActorState);
        if (await handlers.FindAsync(waiting, token) is not { } handler) return null;
        if (job.ActorType == scheduleType &&
            (handler.Schedule is not { } schedule || !await matchesSchedule(job.Source, waiting.Actor, schedule, token))) return null;
        return new JobRoute(handler.Actor, handler.Name);
    }
}
