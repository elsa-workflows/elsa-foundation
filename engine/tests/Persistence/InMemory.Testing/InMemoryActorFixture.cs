using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Durable = Elsa.Workflows.Engine.Durable;
using WorkflowContributions = Elsa.Workflows.Engine.Actors.WorkflowContributions;

namespace Elsa.Workflows.Engine.Persistence.InMemory.Testing;

/// <summary>Composes a public actor against a test's in-memory store.</summary>
internal sealed class InMemoryActorFixture(Elsa.Workflows.Engine.Durable.InMemoryStore store, string ingressNode, int pageSize,
    Func<BoundScope, string, bool>? authorizeOperator = null)
{
    public IIngress Ingress { get; } = new InMemoryIngress(store, new Elsa.Workflows.Engine.Durable.Requests(ingressNode), ingressNode, authorizeOperator);
    public IActorReads Reads { get; } = new ActorList(store, pageSize);

    public Elsa.Workflows.Engine.Durable.IActorType Bind(IActorType actor) =>
        new Durable.ActorAdapter(store, actor, supported: WorkflowContributions.Supported, mappings: WorkflowContributions.InMemory);

    public IActorReads OpenReads(int pageSize) => new ActorList(store, pageSize);

    public Elsa.Workflows.Engine.Durable.InstanceRow? ReadCheckpoint(string tenant, string reference) =>
        store.ReadFoundationActor(tenant, reference).Actor?.Row;

    public static int MessageContentLimit => Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.MessageContentBytes;
    public static int RecoveryCreditLimit => Elsa.Workflows.Engine.Durable.ParkRecoveryCredit.LimitBytes;

    public static Elsa.Workflows.Engine.Durable.InMemoryStore CreateWithParkRetention(Func<long> clock, TimeSpan retention) =>
        new(1, clock) { ParkedRetentionWindow = retention };

    public string ResolveTargetId(BoundScope scope, ActorRef actor) =>
        store.FoundationTarget(scope.Tenant, actor.Id)?.Id ??
        throw new InvalidOperationException("The fixture actor has no physical target.");

    public bool HasConsumedDelivery(string target, string kind) =>
        store.Messages.Values.Any(row => row.Message.Target.Id == target &&
            row.Message.Kind == kind && row.KeptBy == Elsa.Workflows.Engine.Durable.ParkKeepReason.Consumed);

    public bool HasDiscardDrain(string target) => store.Instances[target].ParkDiscard is not null;
}
