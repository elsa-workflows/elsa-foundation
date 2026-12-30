using System.Collections.Immutable;
using Elsa.Actors.Addressing;
using Elsa.Actors.Core;
using Elsa.Actors.Durable;

namespace Elsa.Actors.Testing.InMemory;

/// <summary>Pairs a test host's mapping with the actual in-memory provider's snapshot rule.</summary>
public sealed class InMemoryMapping
{
    private InMemoryMapping(InMemoryContributionMapping mapping) => Binding = mapping;

    internal InMemoryContributionMapping Binding { get; }

    public static InMemoryMapping For<T, TRow>(ContributionRule rule, IActorContributionMapper<T> mapper)
        where T : notnull where TRow : InMemoryRow =>
        new(InMemoryContributionMapping.For<T, TRow>(rule, mapper));

    public static ImmutableArray<TRow> Read<TRow>(IWorkerStore store, CreationAddress address) where TRow : InMemoryRow =>
        ((InMemoryStore)store).ContributionRowsFor<TRow>(address);
}
