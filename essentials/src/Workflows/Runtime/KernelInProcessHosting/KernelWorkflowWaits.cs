using System.Text.Json;
using Elsa.Activities;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Hosting;
using Kernel.Native;
using Kernel.WorkflowActor;

namespace Elsa.Workflows.Runtime.KernelHosting;

internal sealed class KernelWorkflowWaits(KernelShellRuntime runtime, BoundScope tenant, TimeProvider time) : IWorkflowWaits
{
    public async ValueTask<WaitStatus> FindAsync(string runId, string waitId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(waitId);
        var actorReads = await runtime.ReadAsync(cancellationToken);
        if (actorReads is not IActorCommittedStateReads reads)
            throw new NotSupportedException("The selected store does not expose committed workflow waits.");
        var actor = new ActorRef(runId);
        if (await actorReads.GetAsync(tenant, actor, cancellationToken) is not { Header: { } header } ||
            WorkflowActor.DescribeStart(header.Type, header.TypeData)?.Model != NativeExecutionModel.ModelKey ||
            await reads.ReadCommittedStateAsync(tenant, actor, cancellationToken) is not { State: { } state } checkpoint ||
            JsonSerializer.Deserialize<NativeState>(state) is not { } native)
            return new(WaitState.Gone);

        if (native.RegisteredWaitReceipts?.GetValueOrDefault(waitId) is { } resumed)
            return new(WaitState.Resumed, resumed.EventId);
        return checkpoint.Status == ActorStatus.Running && native.Waits.GetValueOrDefault(waitId) is { Kind: "event" }
            ? new(WaitState.Live)
            : new(WaitState.Gone);
    }

    public async ValueTask AcknowledgeAsync(string runId, string waitId, string eventId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        if (await FindAsync(runId, waitId, cancellationToken) is not { State: WaitState.Resumed, EventId: { } saved } ||
            !StringComparer.Ordinal.Equals(saved, eventId)) return;

        var ingress = await runtime.IngressAsync(cancellationToken);
        var reply = await ingress.RequestAsync(tenant, new Target.Ref(new(runId)), Guid.NewGuid().ToString("N"),
            RegisteredWaitAcknowledgment.Kind, JsonSerializer.Serialize(new RegisteredWaitAcknowledgment(waitId, eventId)),
            null, new(null, time.GetUtcNow().AddSeconds(5).ToUnixTimeMilliseconds()), cancellationToken);
        if (reply.Error is not null)
            throw new InvalidOperationException($"The runtime did not acknowledge the committed wait ({reply.Error}).");
    }
}
