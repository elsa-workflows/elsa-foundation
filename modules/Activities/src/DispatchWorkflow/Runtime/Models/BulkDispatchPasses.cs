using System.Text.Json.Serialization;

namespace Elsa.Activities.DispatchWorkflow.Runtime.Models;

/// <summary>
/// The passes of one <c>BulkDispatchWorkflows</c> run (spec 1242 plan §2): the item count, the next item index to
/// schedule, the indexes whose passes have ended and the indexes whose Dispatch outcome already scheduled a slot. It
/// commits with each callback, so a repeated callback cannot schedule a further item and exceed the window, and a second
/// Dispatch completion for a pass (for example after an operator reschedules it) cannot run its slot twice.
/// </summary>
internal sealed record BulkDispatchPasses(int Count, int Next, IReadOnlyList<int> Ended, IReadOnlyList<int> Routed)
{
    [JsonIgnore]
    public bool AllEnded => Ended.Count >= Count;

    public bool IsEnded(int index) => Ended.Contains(index);

    public bool IsRouted(int index) => Routed.Contains(index);

    /// <summary>Marks <paramref name="index"/> as routed to a slot, keeping the list sorted.</summary>
    public BulkDispatchPasses Route(int index) => this with { Routed = Add(Routed, index) };

    /// <summary>Marks <paramref name="index"/> ended, keeping the list sorted.</summary>
    public BulkDispatchPasses End(int index) => this with { Ended = Add(Ended, index) };

    private static int[] Add(IReadOnlyList<int> indexes, int index) => [.. indexes.Append(index).Distinct().Order()];
}
