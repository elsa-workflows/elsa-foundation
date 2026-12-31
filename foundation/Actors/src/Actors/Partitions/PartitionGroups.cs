using Elsa.Actors.Durable;

namespace Elsa.Actors.Partitions;

/// <summary>
/// Extra partitions for work that must not delay the rest, such as a large batch. Names, events and schedules hash over the
/// ordinary partitions, so their number never changes. Each group adds <see cref="Size"/> partitions behind them, and has nodes
/// of its own.
/// <para>
/// Every host makes room for the groups, whether or not its database has any. A host that runs since before a group was added can
/// then take the group's partitions when none of its nodes is left.
/// </para>
/// </summary>
internal static class PartitionGroups
{
    internal const int Size = 64;
    internal const int Most = 4;

    // A node tells through its name which group it serves, because a column for it would change the schema.
    private const string NameMarker = "-group-";

    /// <summary>How many groups fit behind <paramref name="ordinary"/> partitions.</summary>
    internal static int RoomBehind(int ordinary) => Math.Min(Most, (FoundationRootCreator.MaxPartitions - ordinary) / Size);

    /// <summary>How many partitions there are with <paramref name="groups"/> groups behind <paramref name="ordinary"/> partitions.</summary>
    internal static int Total(int ordinary, int groups) => ordinary + groups * Size;

    /// <summary>The partitions of <paramref name="group"/>, counted from 1. Group 0 is the ordinary partitions.</summary>
    internal static VpRange Range(int group, int ordinary) =>
        group == 0 ? new(0, ordinary) : new(ordinary + (group - 1) * Size, ordinary + group * Size);

    /// <summary>The group of <paramref name="partition"/>. Group 0 is the ordinary partitions.</summary>
    internal static int Of(int partition, int ordinary) => partition < ordinary ? 0 : (partition - ordinary) / Size + 1;

    /// <summary>The name of a node that serves <paramref name="group"/>.</summary>
    internal static string NodeOf(int group, string node) => FormattableString.Invariant($"{node}{NameMarker}{group}");

    /// <summary>The group that <paramref name="node"/> serves, which its name ends with: 0 for a node of the ordinary partitions.</summary>
    internal static int ServedBy(string node)
    {
        var marker = node.LastIndexOf(NameMarker, StringComparison.Ordinal);
        return marker >= 0 && int.TryParse(node.AsSpan(marker + NameMarker.Length), out var group) && group is > 0 and <= Most ? group : 0;
    }
}
