using Elsa.Actors.Testing.InMemory;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Simulation;

/// <summary>A host supplies its actor, contribution bindings and start operation to the store checks.</summary>
public sealed class ScenarioActor(ActorCore.IActorType actor, ContributionRule[] rules, InMemoryMapping[] mappings,
    Func<ActorCore.IIngress, ActorCore.IActorReads, ActorCore.BoundScope, Func<string, Task<ActorCore.ActorRef>>> connect)
{
    internal string Type => actor.Type;
    internal ActorAdapter Bind(InMemoryStore store) =>
        new(store, actor, supported: rules, mappings: mappings.Select(mapping => mapping.Binding).ToArray());

    internal Func<string, Task<ActorCore.ActorRef>> Connect(ActorCore.IIngress ingress, ActorCore.IActorReads reads, ActorCore.BoundScope scope) =>
        connect(ingress, reads, scope);
}
