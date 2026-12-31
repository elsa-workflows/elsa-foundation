using System.Text.Json;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Engine.Durable;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;

namespace Elsa.Workflows.Engine.Hosting;

/// <summary>Finds the activity, published workflow or schedule of this shell that runs a background job.</summary>
internal sealed class EngineJobHandlers(EngineJobs jobs, PersistenceScope persistenceScope, BoundScope tenant,
    NativeExecutionModel model, WorkflowActor workflows, ScheduleActor? schedules) : IJobHandlers
{
    public bool CarriesWorkForItsStarter(string actorType, string typeData) => EngineExecutableSelection.IsDetachedWork(actorType, typeData);

    public async ValueTask<JobHandler?> FindAsync(WaitingJob job, CancellationToken token)
    {
        try
        {
            if (job.ActorType == ScheduleActor.ActorType) return ReadSchedule(job) is { } schedule ? new(schedules!, Schedule: schedule) : null;
            if (CarriesWorkForItsStarter(job.ActorType, job.TypeData)) return ReadDetachedWork(job) is { } work ? new(workflows, work.Name) : null;
            return EngineExecutableSelection.Read(job.ActorType, job.TypeData) is { } start
                ? await FindExecutableAsync(job, start.Workflow, token) : null;
        }
        catch (JsonException) { return null; }
    }

    private RegisteredWorkRequest? ReadDetachedWork(WaitingJob job) =>
        job.Key == DetachedRegisteredWork.JobKey &&
        ReadArguments<DetachedRegisteredWorkRequest>(job, DetachedRegisteredWork.ModelKey) is { RunId.Length: > 0, Work: { } work } &&
        CanRun(work) ? work : null;

    private async ValueTask<JobHandler?> FindExecutableAsync(WaitingJob job, string executable, CancellationToken token)
    {
        if (WorkflowActor.DescribeStart(job.ActorType, job.TypeData)?.ExecutableSelection is not { } selection) return null;
        try
        {
            if (RegisteredWork.WaitId(job.Key) is { } wait)
                return ReadWork(job, wait) is { } work && await model.CanRouteRegisteredWaitAsync(executable, selection, work.Node, token)
                    ? new(workflows, work.Name) : null;
            return ReadArguments<BackgroundArgs>(job) is { } arguments && arguments.ExecutableSelection == selection &&
                await model.FindPublishedLeafAsync(executable, arguments, token) is { } activity ? new(workflows, activity.Hosted?.Activity) : null;
        }
        catch (NativeMappingRefusedException refusal) when (refusal.IsRegistrationRefusal)
        {
            jobs.ReportMissingActivity(executable, refusal.Message);
            return null;
        }
    }

    private JobSchedule? ReadSchedule(WaitingJob job)
    {
        if (schedules?.ReadPickupOccurrence(job.Tenant, job.Actor, job.Key, job.Arguments, job.Deadline, job.ScheduleState) is not { } occurrence) return null;
        var scope = new TriggerScope(persistenceScope, persistenceScope.Value == PersistenceScope.DefaultValue ? null : tenant.Tenant);
        return EngineScheduleAuthority.ReadOffer(occurrence, scope, tenant) is { Occurrence: var verified }
            ? new(verified.Executable.DefinitionId, verified.ScheduleKey) : null;
    }

    private RegisteredWorkRequest? ReadWork(WaitingJob job, string wait) =>
        ReadArguments<RegisteredWorkRequest>(job) is { } work && work.WaitId == wait && CanRun(work) ? work : null;

    private bool CanRun(RegisteredWorkRequest work) =>
        work is { Name: not null, Node.Length: > 0, WaitId.Length: > 0, EffectKey.Length: > 0 } && jobs.Find(work.Name) is not null;

    private static T? ReadArguments<T>(WaitingJob job, string execution = NativeExecutionModel.ModelKey) where T : class =>
        job.Arguments is { } arguments && JsonSerializer.Deserialize<WorkflowActor.WorkflowJobArguments>(arguments) is { Arguments: { } inner } envelope &&
        envelope.Model == execution ? JsonSerializer.Deserialize<T>(inner) : null;
}
