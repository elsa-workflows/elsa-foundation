using System.Collections.Concurrent;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>
/// The published source a start selects, remembered per artifact and selection for as long as the served snapshot it was
/// resolved against is current (#6350): any change of served slots, a new activation, revision or slot, starts again. Only the atomic admission route reads it: its commit re-checks the exact source and
/// slot under FOR SHARE, so an entry that went stale between snapshot refreshes ends in a refusal, as the same race
/// between the dispatcher's unlocked reads and the commit does today.
/// </summary>
internal sealed class KernelPublishedSourceCache
{
    private const int MaxEntries = 4_096;
    private readonly ConcurrentDictionary<(string Scope, string ArtifactId, WorkflowExecutableSourceSelection? Selection), Entry> _entries = new();

    /// <summary>The remembered source when the served snapshot it was resolved against is still current.</summary>
    internal WorkflowExecutableSourceReference? Find(string scope, string artifactId, WorkflowExecutableSourceSelection? selection,
        KernelServing serving) =>
        _entries.TryGetValue((scope, artifactId, selection), out var entry) && entry.Generation == serving.Generation
            ? entry.Source : null;

    /// <summary>Remembers a source resolved against the served <paramref name="generation"/>, read before the resolution.</summary>
    internal void Remember(string scope, string artifactId, WorkflowExecutableSourceSelection? selection,
        WorkflowExecutableSourceReference source, long generation)
    {
        // Bounded: past the limit the set starts again, and the next starts resolve their source once more.
        if (_entries.Count >= MaxEntries) _entries.Clear();
        _entries[(scope, artifactId, selection)] = new(source, generation);
    }

    /// <summary>Forgets a source whose start the commit refused for its target, so the next start resolves again.</summary>
    internal void Forget(string scope, string artifactId, WorkflowExecutableSourceSelection? selection) =>
        _entries.TryRemove((scope, artifactId, selection), out _);

    private sealed record Entry(WorkflowExecutableSourceReference Source, long Generation);
}
