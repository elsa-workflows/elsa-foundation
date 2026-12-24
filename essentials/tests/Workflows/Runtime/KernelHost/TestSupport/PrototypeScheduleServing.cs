using Kernel.Foundation.Contracts;
using Kernel.WorkflowActor;
using Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.TestSupport;

public static class PrototypeScheduleServing
{
    public static KernelServing WithPrototypeSchedules(this KernelServing serving, Func<string, string?>? cronError = null)
    {
        serving.PrototypeScheduleStarts = workflow => [.. PrototypeSchedules.ForPublications([workflow], cronError).All];
        return serving;
    }

    internal static ScheduleOccurrence? ReadPendingOffer(ScheduleActor actor, ActorHeader header, JobSpec job, string state) =>
        actor.ReadPickupOccurrence(header.Tenant, header.Ref, job.Key, job.Arguments, job.Deadline!.Value, state);
}
