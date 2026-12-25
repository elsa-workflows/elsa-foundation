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
            if (job.ActorType == ScheduleActor.ActorType) return ReadSchedule(job) is { } schedule ? new(schedules!, Schedule: schedule) : null;
            if (CarriesWorkForItsStarter(job.ActorType, job.TypeData)) return ReadDetachedWork(job) is { } work ? new(workflows, work.Name) : null;
            return KernelExecutableSelection.Read(job.ActorType, job.TypeData) switch
            {
                null => null,
                { Executable: null } start => FindHostWorkflow(job, start),
                { } start => await FindExecutableAsync(job, start.Workflow, token)
            };
        }
        catch (JsonException) { return null; }
    }

    private RegisteredWorkRequest? ReadDetachedWork(WaitingJob job) =>
        job.Key == DetachedRegisteredWork.JobKey &&
        ReadArguments<DetachedRegisteredWorkRequest>(job, DetachedRegisteredWork.ModelKey) is { RunId.Length: > 0, Work: { } work } &&
        CanRun(work) ? work : null;

    private JobHandler? FindHostWorkflow(WaitingJob job, KernelExecutableSelection start)
    {
        if (serving.FindHostWorkflow(start.Workflow, start.Definition) is not { } host) return null;
        if (RegisteredWork.WaitId(job.Key) is { } wait)
            return ReadWork(job, wait) is { } work && NativeExecutionModel.SupportsRegisteredWait(host, work.Node) ? Bind(work.Name) : null;
        return ReadArguments<BackgroundArgs>(job) is { } arguments && NativeExecutionModel.FindHostLeaf(host, arguments) is { } activity
            ? Bind(activity.Hosted?.Activity) : null;

        JobHandler Bind(string? name) => new(new WorkflowActor([model.BoundTo(host)]), name);
    }

    private async ValueTask<JobHandler?> FindExecutableAsync(WaitingJob job, string executable, CancellationToken token)
    {
        if (WorkflowActor.DescribeStart(job.ActorType, job.TypeData)?.ExecutableSelection is not { } selection) return null;
        if (RegisteredWork.WaitId(job.Key) is { } wait)
            return ReadWork(job, wait) is { } work && await model.CanRouteRegisteredWaitAsync(executable, selection, work.Node, token)
                ? new(workflows, work.Name) : null;
        return ReadArguments<BackgroundArgs>(job) is { } arguments && arguments.ExecutableSelection == selection &&
            await model.FindPublishedLeafAsync(executable, arguments, token) is { } activity ? new(workflows, activity.Hosted?.Activity) : null;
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
