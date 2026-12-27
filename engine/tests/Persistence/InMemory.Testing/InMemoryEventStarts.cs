using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.InMemory.Testing;

/// <summary>Starts by event for the simulation. Only the in-memory store has them.</summary>
public static class InMemoryEventStarts
{
    /// <summary>Starts a workflow from <paramref name="spec"/> for every event of the key. A null spec removes the registration.</summary>
    public static ValueTask SetStartAsync(this IIngress ingress, BoundScope scope, string key, string wait, StartSpec? spec,
        CancellationToken cancellationToken = default) =>
        ((InMemoryIngress)ingress).SetStartAsync(scope, key, wait, spec, cancellationToken);
}
