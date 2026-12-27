using System.Text.Json;
using Elsa.Activities;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;

namespace Elsa.Workflows.Engine.Hosting;

internal sealed class EngineWorkflowWaits(EngineShellRuntime runtime, BoundScope tenant) : IWorkflowWaits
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
        {
            var acknowledged = await runtime.ReadAcknowledgedRegisteredWaitsAsync(tenant.Tenant, actor,
                new Dictionary<string, string>(StringComparer.Ordinal) { [waitId] = resumed.EventId }, cancellationToken);
            return acknowledged.Contains(waitId) ? new(WaitState.Gone) : new(WaitState.Resumed, resumed.EventId);
        }
        if (checkpoint.Status != ActorStatus.Running && !checkpoint.Parked) return new(WaitState.Gone);
        var wait = native.Waits.FirstOrDefault(pair => (pair.Value.PublicWaitId ?? pair.Key) == waitId).Value;
        if (wait is null || wait.Kind != "event" && wait.OpeningWaitPrefix is null) return new(WaitState.Gone);
        if (checkpoint.Parked) return new(WaitState.Parked);
        return new(wait.OpeningWaitPrefix is null ? WaitState.Live : WaitState.Opening);
    }

    public async ValueTask AcknowledgeAsync(string runId, string waitId, string eventId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        if (await FindAsync(runId, waitId, cancellationToken) is not { State: WaitState.Resumed, EventId: { } saved } ||
            !StringComparer.Ordinal.Equals(saved, eventId)) return;

        await runtime.AcknowledgeRegisteredWaitAsync(runId, waitId, eventId, cancellationToken);
    }
}
