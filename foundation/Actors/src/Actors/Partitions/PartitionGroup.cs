namespace Elsa.Actors.Partitions;

/// <summary>A partition group (<see cref="PartitionGroups"/>) as a host serves it.</summary>
/// <param name="Number">1 to <see cref="HighestNumber"/>. It decides which partitions the group has, so every host of a database gives a group the same number.</param>
/// <param name="Name">What the metrics and the log call the group.</param>
/// <param name="Owners">
/// How many owners this host runs for the group, beside its ordinary owners. A host with 0 can still place starts in the group, which
/// another host then runs.
/// </param>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record PartitionGroup(int Number, string Name, int Owners)
{
    /// <summary>The highest <see cref="Number"/>.</summary>
    public const int HighestNumber = PartitionGroups.Most;
}
