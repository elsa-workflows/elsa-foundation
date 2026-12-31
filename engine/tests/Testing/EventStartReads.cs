using Elsa.Workflows.Engine.Actors;

namespace Elsa.Workflows.Engine.Testing;

public static class EventStartReads
{
    /// <summary>Every start that is pending now, in the order in which events asked for them.</summary>
    public static async Task<IReadOnlyList<EventStartTarget>> ListPendingAsync(this IEventStartAdmissions starts, CancellationToken token = default)
    {
        var pending = new List<EventStartTarget>();
        for (long after = 0; await starts.ReadPendingPageAsync(after, long.MaxValue, 64, token) is [.., var last] page; after = last.Ordinal)
            pending.AddRange(page.Select(item => item.Target));
        return pending;
    }
}
