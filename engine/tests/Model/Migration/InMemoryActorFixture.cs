using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using ActorDurable = Elsa.Actors.Durable;
using WorkflowContributions = Elsa.Workflows.Engine.Actors.WorkflowContributions;

namespace Elsa.Workflows.Engine.Model.Migration;

/// <summary>Binds migration test actors to the in-memory store with the workflow contribution rules.</summary>
internal sealed class InMemoryActorFixture(InMemoryFixture store, string ingressNode, int pageSize,
    Func<BoundScope, string, bool>? authorizeOperator = null)
{
    public IIngress Ingress { get; } = store.Ingress(new RequestLog(ingressNode), ingressNode, authorizeOperator);
    public IActorReads Reads { get; } = store.Reads(pageSize);

    public BoundActor Bind(Elsa.Actors.Core.IActorType actor) =>
        store.Bind(actor, supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported);

    public IActorReads OpenReads(int pageSize) => store.Reads(pageSize);

    public ActorDurable.InstanceRow? ReadCheckpoint(string tenant, string reference) =>
        store.Row(tenant, reference);

    public static int MessageContentLimit => ActorDurable.FoundationMetadataLimits.MessageContentBytes;
    public static int RecoveryCreditLimit => ActorDurable.FoundationMetadataLimits.RecoveryBytes;

    public static InMemoryFixture CreateWithParkRetention(Func<long> clock, TimeSpan retention) =>
        new(1, clock, parkedRetentionWindow: retention);

    public string ResolveTargetId(BoundScope scope, ActorRef actor) =>
        store.FoundationTarget(scope.Tenant, actor.Id)?.Id ??
        throw new InvalidOperationException("The fixture actor has no physical target.");

    public bool HasConsumedDelivery(string target, string kind) => store.HasConsumedDelivery(target, kind);
    public bool HasDiscardDrain(string target) => store.HasDiscardDrain(target);
}
