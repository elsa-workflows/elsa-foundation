using System.Collections.Concurrent;

namespace Elsa.Endurance.Checks;

/// <summary>Everything that broke a promise. A run without findings passes.</summary>
internal sealed class Findings(RunLog log)
{
    private readonly ConcurrentDictionary<(string Kind, string Subject), string> _all = new();

    public IEnumerable<(string Kind, string Subject, string Text)> All =>
        _all.Select(finding => (finding.Key.Kind, finding.Key.Subject, finding.Value)).OrderBy(finding => finding);

    /// <summary>Adds a finding, unless the same subject already has one of this kind.</summary>
    public void Add(string kind, string subject, string text)
    {
        if (_all.TryAdd((kind, subject), text)) log.Write($"FINDING {kind}: {subject}: {text}");
    }
}
