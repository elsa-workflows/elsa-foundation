namespace Elsa.Workflows.Engine.Durable;

/// <summary>
/// Which of its partitions an owner reads with its next poll.
/// <para>
/// While a poll brings everything that waits, every poll reads all partitions. A poll that comes back full leaves a rest
/// behind, in partitions that the page does not name. From then on the owner goes round: it reads a stretch of partitions,
/// and the next poll goes on behind it. A stretch that comes back short is empty. One that comes back full is halved, and a
/// single partition that fills a page has had its turn. So no partition waits for more than one round, however much
/// waits in the others. A stretch that brings less than half a page is doubled, until a poll reads all partitions again.
/// </para>
/// <para>It lives for one period of ownership.</para>
/// </summary>
internal sealed class InboxRound
{
    private const int All = int.MaxValue;

    private int _from;          // the partition id at which the next stretch begins
    private int _width = All;   // how many partitions it has

    /// <summary>The partitions that the next poll reads, in the order of the round. It is <paramref name="held"/> itself when that is all of them.</summary>
    /// <param name="held">The partitions that the owner holds, in ascending id.</param>
    internal IReadOnlyList<PartitionFence> Next(IReadOnlyList<PartitionFence> held)
    {
        if (_width >= held.Count) return held;
        var first = 0;
        while (first < held.Count && held[first].Partition < _from) first++;
        var stretch = new PartitionFence[_width];
        for (var i = 0; i < stretch.Length; i++) stretch[i] = held[(first + i) % held.Count];
        return stretch;
    }

    /// <summary>Takes in what a poll of <paramref name="read"/> brought.</summary>
    /// <param name="held">The partitions that the owner held when it asked.</param>
    /// <param name="read">What <see cref="Next"/> gave for them.</param>
    /// <param name="messages">How many messages the poll brought.</param>
    /// <param name="limit">How many it brings at most.</param>
    internal void Answered(IReadOnlyList<PartitionFence> held, IReadOnlyList<PartitionFence> read, int messages, int limit)
    {
        if (messages >= limit)
        {
            if (read.Count > 1) _width = read.Count / 2;
            else (_from, _width) = (read[0].Partition + 1, 1);
            return;
        }
        if (read.Count == held.Count)
        {
            _width = All;
            return;
        }
        _from = read[^1].Partition + 1;
        var width = messages * 2 < limit ? read.Count * 2L : read.Count;
        _width = width >= held.Count ? All : (int)width;
    }

    /// <summary>Starts again, for a new period of ownership.</summary>
    internal void Clear() => (_from, _width) = (0, All);
}
