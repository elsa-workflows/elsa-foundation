using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.TestSupport;

/// <summary>What the checks ask of a partition's journal, on any store.</summary>
public static class JournalReads
{
    /// <summary>The rows of one instance past a position, in order.</summary>
    public static async ValueTask<IReadOnlyList<JournalRow>> ReadJournalOfAsync(this IKernelStore store, int partition, string instance, long after,
        CancellationToken cancellationToken = default) =>
        [.. (await store.ReadJournalAsync(partition, after, int.MaxValue, cancellationToken)).Where(row => row.Instance == instance)];
}
