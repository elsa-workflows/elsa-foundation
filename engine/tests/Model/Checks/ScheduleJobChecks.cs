using System.Collections.Concurrent;
using Elsa.Workflows.Engine.Actors;
using Contract = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class ScheduleJobChecks
{
    internal static ActorJobHost Create(string tenant, string model, Contract.IActorType actor,
        ConcurrentQueue<string?> states, TaskCompletionSource<JobOffer> offered, Func<JobSource, Contract.ActorRef, bool> current) =>
        WorkflowJobRouting.CreateWorkers(new(new ScheduleHandlers(actor, states), [ContractScopes.Bind(tenant)], [JobPool.Default], [], 1, 1, _ => { }, TimeSpan.Zero,
            (offer, _) => { offered.TrySetResult(offer); return ValueTask.CompletedTask; }), model,
            (job, reference, schedule, _) => ValueTask.FromResult(current(job, reference) && schedule == new JobSchedule("orders", "daily")));

    private sealed class ScheduleHandlers(Contract.IActorType actor, ConcurrentQueue<string?> states) : IJobHandlers
    {
        public bool CarriesWorkForItsStarter(string actorType, string typeData) => false;

        public ValueTask<JobHandler?> FindAsync(WaitingJob job, CancellationToken token)
        {
            states.Enqueue(job.ScheduleState);
            return ValueTask.FromResult<JobHandler?>(new(actor, "publish", new("orders", "daily")));
        }
    }
}
