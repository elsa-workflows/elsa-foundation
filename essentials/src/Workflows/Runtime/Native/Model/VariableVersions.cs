using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Kernel.Native;

/// <summary>
/// A variable's version and the step that last changed it (spec 1221 FR-001, #6796). A variable that no step has
/// written is at version 0. The kernel compares versions only: a write never compares digests, so a value that moved
/// and came back is still a newer version.
/// </summary>
internal sealed record VariableVersion(long Version, string? Writer);

public sealed partial class NativeState
{
    /// <summary>Each written variable's version, by location (<see cref="Burst.WorkflowLocation"/> and the scope prefixes).</summary>
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Dictionary<string, VariableVersion>? VariableVersions { get; set; }
}

public sealed partial class Frame
{
    /// <summary>
    /// The step's read set (spec 1221 FR-002, FR-003): each variable it read, by location, with the version it saw. It is
    /// kept while the step waits, so a write after a resume is judged on what the step read before it waited.
    /// </summary>
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Dictionary<string, long>? VariableReads { get; set; }

    /// <summary>
    /// Under Fault (spec 1221 FR-012), the value the step read of each variable, by location: the exact check compares it
    /// with the current value where ADR 0091's stored digests would be compared.
    /// </summary>
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Dictionary<string, JsonNode?>? VariableReadValues { get; set; }
}

internal sealed partial class Burst
{
    /// <summary>The location prefix of a workflow variable.</summary>
    internal const string WorkflowLocation = "w:/";

    /// <summary>The code of the lost-update warning (spec 1221 FR-011).</summary>
    internal const string LostUpdateCode = "variable.lost-update";

    /// <summary>Where a write of <paramref name="name"/> from <paramref name="frame"/> goes, as <see cref="Assign"/> resolves it, and the scope that holds it.</summary>
    private (string Location, Dictionary<string, JsonNode?> Scope) Locate(Frame? frame, string name)
    {
        foreach (var (at, scope) in VisibleScopeEntries(frame))
            if (scope.ContainsKey(name)) return (at + name, scope);
        return BodyScopeEntry(frame) is var (body, values) ? (body + name, values) : (WorkflowLocation + name, _s.Variables);
    }

    /// <summary>Where a computed read of <paramref name="name"/> in a composite's lexical scope resolves, as <see cref="ReadInScope"/> reads it.</summary>
    private string LocateInScope(Frame owner, string lexicalScope, string name, bool closed)
    {
        foreach (var (at, values) in LexicalEntries(owner.Id, lexicalScope, new(StringComparer.Ordinal)))
            if (values.ContainsKey(name)) return at + name;
        return closed ? $"s:{lexicalScope}/{name}" : Locate(owner, name).Location;
    }

    /// <summary>A read-set location of <paramref name="from"/>'s own variables, moved to <paramref name="to"/> (a retry's successor).</summary>
    private static string Rekeyed(string location, string from, string to) =>
        location.StartsWith($"f:{from}/", StringComparison.Ordinal) ? $"f:{to}/{location[(from.Length + 3)..]}" : location;

    /// <summary>
    /// Moves the versions of <paramref name="from"/>'s own variables to <paramref name="to"/>, a retry's successor, which carries
    /// its scope. Done when the retry is accepted, before the source's versions would be dropped with its frame.
    /// </summary>
    private void MoveVersions(string from, string to)
    {
        if (_s.VariableVersions is not { } versions) return;
        foreach (var location in versions.Keys.Where(key => key.StartsWith($"f:{from}/", StringComparison.Ordinal)).ToArray())
        {
            versions[Rekeyed(location, from, to)] = versions[location];
            versions.Remove(location);
        }
    }

    private VariableVersion VersionAt(string location) => _s.VariableVersions?.GetValueOrDefault(location) ?? new VariableVersion(0, null);

    /// <summary>
    /// Notes that <paramref name="frame"/> read the variable at <paramref name="location"/>. The first read of a variable
    /// is its base (FR-006): a later read does not move it. A Fault node also keeps the value it read.
    /// </summary>
    private void NoteRead(Frame? frame, string location, JsonNode? value)
    {
        if (frame is null || !(frame.VariableReads ??= new(StringComparer.Ordinal)).TryAdd(location, VersionAt(location).Version)) return;
        if (_wf.Nodes.GetValueOrDefault(frame.Node)?.FaultsOnLostUpdate == true)
            (frame.VariableReadValues ??= new(StringComparer.Ordinal))[location] = value?.DeepClone();
    }

    /// <summary>
    /// The exact check of a Fault node (spec 1221 FR-009, FR-012): a write on a stale base whose variable now holds another
    /// value than the step read faults the step with the lost update, and none of its writes apply. A stale base whose
    /// value came back applies. Returns whether the step faulted.
    /// </summary>
    /// <summary>The name to show for the variable at <paramref name="location"/>: the author's, where the host keeps a workflow variable under another.</summary>
    private string Shown(string location, string name) =>
        location.StartsWith(WorkflowLocation, StringComparison.Ordinal) && _wf.VariableLabels.TryGetValue(name, out var declared) ? declared : name;

    private bool RefusesLostUpdate(Frame frame, IEnumerable<string> names)
    {
        if (frame.VariableReadValues is not { } readValues) return false;
        foreach (var name in names)
        {
            var (location, scope) = Locate(frame, name);
            var current = VersionAt(location);
            if (frame.VariableReads?.TryGetValue(location, out var seen) != true || seen == current.Version ||
                !readValues.TryGetValue(location, out var read) || JsonNode.DeepEquals(read, scope.GetValueOrDefault(name)))
                continue;
            Fail(frame, new ActivityFault(LostUpdateCode,
                $"Variable '{Shown(location, name)}' was read on version {seen}, which {Replacer(current)} replaced with version {current.Version} before this step wrote it. " +
                "This step is strict about read-modify-write, so it faulted and none of its writes applied. A retry keeps the values this step read, so it would fault the same way."));
            return true;
        }
        return false;
    }

    /// <summary>
    /// Applies a write under the commit rule (spec 1221 FR-009). A write by a step that never read the variable is blind
    /// and applies. A write whose base is the current version applies. A write on a stale base applies too, the last
    /// write wins, and, in the default mode, the step records a lost-update warning naming both writers (FR-011); a Fault
    /// node reaches here only when the value came back. A value equal to the current one applies nothing and keeps the
    /// version. The writer's own base advances to what it wrote (FR-007).
    /// </summary>
    private void Commit(Frame frame, string name, string location, Dictionary<string, JsonNode?> scope, JsonNode? value)
    {
        var current = VersionAt(location);
        if (frame.VariableReads?.TryGetValue(location, out var seen) == true && seen != current.Version &&
            _wf.Nodes.GetValueOrDefault(frame.Node)?.FaultsOnLostUpdate != true)
            Warn(frame, LostUpdate(frame, Shown(location, name), seen, current));
        var unchanged = scope.TryGetValue(name, out var previous) && JsonNode.DeepEquals(previous, value);
        scope[name] = value;
        var resulting = unchanged ? current : new VariableVersion(checked(current.Version + 1), frame.Node);
        if (!unchanged) (_s.VariableVersions ??= new(StringComparer.Ordinal))[location] = resulting;
        if (frame.VariableReads?.ContainsKey(location) == true) frame.VariableReads[location] = resulting.Version;
        if (frame.VariableReadValues?.ContainsKey(location) == true) frame.VariableReadValues[location] = value?.DeepClone();

        // ADR 0100 records admitted assignments independently of whether the variable version advances.
        if (ReferenceEquals(scope, _s.Variables) && options.AssignmentCapture is { } policy && turn.CapturesPublishedAssignments &&
            _wf.CapturedVariable is { } selected && selected.Name == name)
            CaptureAssignment(policy, selected, frame.Id, value);
    }

    /// <summary>
    /// Forgets the versions of variables whose frame or lexical scope has ended, such as a loop iteration's, so that the
    /// state does not grow with every pass. A workflow variable's version is kept.
    /// </summary>
    private void PruneVariableVersions()
    {
        if (_s.VariableVersions is not { } versions) return;
        foreach (var location in versions.Keys.ToArray())
        {
            var end = location.IndexOf('/', StringComparison.Ordinal);
            var owner = location[2..Math.Max(end, 2)];
            // A frame queued to start, such as a retry's successor, keeps the versions of the scope it carries.
            var ended = location.StartsWith("f:", StringComparison.Ordinal) ? !_s.Frames.ContainsKey(owner) && !_s.Agenda.Any(work => work.Frame == owner && !work.Resume)
                : location.StartsWith("s:", StringComparison.Ordinal) && _s.LexicalScopes?.ContainsKey(owner) != true;
            if (ended) versions.Remove(location);
        }
        if (versions.Count == 0) _s.VariableVersions = null;
    }

    private static string Replacer(VariableVersion current) => current.Writer is { } named ? $"another step ('{named}')" : "another write";

    private static NativeWarning LostUpdate(Frame frame, string name, long seen, VariableVersion current)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["variable"] = name,
            ["baseVersion"] = seen.ToString(CultureInfo.InvariantCulture),
            ["currentVersion"] = current.Version.ToString(CultureInfo.InvariantCulture),
            ["writer"] = frame.Node
        };
        if (current.Writer is { } writer) details["overwrittenWriter"] = writer;
        return new(LostUpdateCode,
            $"Variable '{name}' was written on version {seen}, which {Replacer(current)} replaced with version {current.Version} before this write. " +
            "This write applied over it (the last write wins).",
            Details: details);
    }
}
