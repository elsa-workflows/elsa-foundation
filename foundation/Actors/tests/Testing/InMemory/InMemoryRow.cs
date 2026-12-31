using Elsa.Actors.Durable;

namespace Elsa.Actors.Testing.InMemory;

/// <summary>A test provider row. A mutable implementation must copy everything it retains.</summary>
public abstract record InMemoryRow : IInMemoryContributionRow
{
    public abstract InMemoryRow Snapshot();

    IInMemoryContributionRow IInMemoryContributionRow.Snapshot() => Snapshot();
}
