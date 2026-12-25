using System.Text.Json;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Durable;
using Kernel.Foundation.Contracts;
using Kernel.Native;
using Kernel.WorkflowActor;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>Finds the activity, published workflow, host workflow or schedule of this shell that runs a background job.</summary>
internal sealed class KernelJobHandlers(KernelJobs jobs, PersistenceScope persistenceScope, BoundScope tenant, KernelServing serving,
    NativeExecutionModel model, WorkflowActor workflows, ScheduleActor? schedules) : IJobHandlers
{
    public bool CarriesWorkForItsStarter(string actorType, string typeData) => KernelExecutableSelection.IsDetachedWork(actorType, typeData);

    public async ValueTask<JobHandler?> FindAsync(WaitingJob job, CancellationToken token)
    {
        try
        {
            if (job.ActorType == ScheduleActor.ActorType) return ReadSchedule(job) is { } schedule ? new(schedules!, schedule) : null;
            if (CarriesWorkForItsStarter(job.ActorType, job.TypeData)) return RunsDetachedWork(job) ? new(workflows) : null;
            return KernelExecutableSelection.Read(job.ActorType, job.TypeData) switch
            {
                null => null,
                { Executable: null } start => BindHostWorkflow(job, start) is { } host ? new(host) : null,
                { } start => await RunsExecutableAsync(job, start.Workflow, token) ? new(workflows) : null
            };
        }
        catch (JsonException) { return null; }
    }

    private bool RunsDetachedWork(WaitingJob job) =>
        job.Key == DetachedRegisteredWork.JobKey &&
        ReadArguments<DetachedRegisteredWorkRequest>(job, DetachedRegisteredWork.ModelKey) is { RunId.Length: > 0, Work: { } work } &&
        CanRun(work);

    private WorkflowActor? BindHostWorkflow(WaitingJob job, KernelExecutableSelection start)
    {
        if (serving.FindHostWorkflow(start.Workflow, start.Definition) is not { } host) return null;
        var runs = RegisteredWork.WaitId(job.Key) is { } wait
            ? ReadWork(job, wait) is { } work && NativeExecutionModel.SupportsRegisteredWait(host, work.Node)
            : ReadArguments<BackgroundArgs>(job) is { } activity && NativeExecutionModel.SupportsHostJob(host, activity);
        return runs ? new WorkflowActor([model.BoundTo(host)]) : null;
    }

    private async ValueTask<bool> RunsExecutableAsync(WaitingJob job, string executable, CancellationToken token)
    {
        if (WorkflowActor.DescribeStart(job.ActorType, job.TypeData)?.ExecutableSelection is not { } selection) return false;
        if (RegisteredWork.WaitId(job.Key) is { } wait)
            return ReadWork(job, wait) is { } work &&
                await model.CanRouteRegisteredWaitAsync(executable, selection, work.Node, token);
        return ReadArguments<BackgroundArgs>(job) is { } activity && activity.ExecutableSelection == selection &&
            await model.CanRoutePublishedLeafAsync(executable, activity, token);
    }

    private JobSchedule? ReadSchedule(WaitingJob job)
    {
        if (schedules?.ReadPickupOccurrence(job.Tenant, job.Actor, job.Key, job.Arguments, job.Deadline, job.ScheduleState) is not { } occurrence) return null;
        var scope = new TriggerScope(persistenceScope, persistenceScope.Value == PersistenceScope.DefaultValue ? null : tenant.Tenant);
        return KernelScheduleAuthority.ReadOffer(occurrence, scope, tenant, out _, out _) is { } offer
            ? new(offer.Executable.DefinitionId, offer.ScheduleKey) : null;
    }

    private RegisteredWorkRequest? ReadWork(WaitingJob job, string wait) =>
        ReadArguments<RegisteredWorkRequest>(job) is { } work && work.WaitId == wait && CanRun(work) ? work : null;

    private bool CanRun(RegisteredWorkRequest work) =>
        work is { Name: not null, Node.Length: > 0, WaitId.Length: > 0, EffectKey.Length: > 0 } && jobs.Find(work.Name) is not null;

    private static T? ReadArguments<T>(WaitingJob job, string execution = NativeExecutionModel.ModelKey) where T : class =>
        job.Arguments is { } arguments && JsonSerializer.Deserialize<WorkflowActor.WorkflowJobArguments>(arguments) is { Arguments: { } inner } envelope &&
        envelope.Model == execution ? JsonSerializer.Deserialize<T>(inner) : null;
}
