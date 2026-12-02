using System.Collections.Concurrent;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>
/// The published source a start selects, remembered per artifact and selection while its served slot keeps the same
/// activation and revision (#6350). Only the atomic admission route reads it: its commit re-checks the exact source and
/// slot under FOR SHARE, so an entry that went stale between snapshot refreshes ends in a refusal, as the same race
/// between the dispatcher's unlocked reads and the commit does today.
/// </summary>
internal sealed class KernelPublishedSourceCache
{
    private const int MaxEntries = 4_096;
    private readonly ConcurrentDictionary<(string Scope, string ArtifactId, WorkflowExecutableSourceSelection? Selection), Entry> _entries = new();

    /// <summary>The remembered source when its served slot still has the activation and revision it was resolved against.</summary>
    internal WorkflowExecutableSourceReference? Find(string scope, string artifactId, WorkflowExecutableSourceSelection? selection,
        KernelServing serving) =>
        _entries.TryGetValue((scope, artifactId, selection), out var entry) && serving.Find(entry.SlotId) is { } served &&
        served.ActivationId == entry.ActivationId && served.Revision == entry.Revision
            ? entry.Source : null;

    internal void Remember(string scope, string artifactId, WorkflowExecutableSourceSelection? selection,
        WorkflowExecutableSourceReference source, KernelServedSlot served)
    {
        // Bounded: past the limit the set starts again, and the next starts resolve their source once more.
        if (_entries.Count >= MaxEntries) _entries.Clear();
        _entries[(scope, artifactId, selection)] = new(source, served.SlotId, served.ActivationId, served.Revision);
    }

    private sealed record Entry(WorkflowExecutableSourceReference Source, string SlotId, string ActivationId, long Revision);
}
