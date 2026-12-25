using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Kernel.Native;

internal sealed record LexicalScopeInfo(string Owner, string? Parent);

internal sealed record LexicalResource(string Owner, string? Parent, Dictionary<string, JsonNode?> Values);

public sealed partial class NativeState
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Dictionary<string, LexicalResource>? LexicalScopes { get; set; }
}
public sealed partial class Frame
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? LexicalScope { get; set; }
}
public sealed partial class Work
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? LexicalScope { get; set; }
}

internal static class LexicalScopes
{
    internal static void Terminate(NativeState state)
    {
        // Forced workflow termination retains its other forensic state but retires all lexical handles/resources.
        state.LexicalScopes = null;
        foreach (var frame in state.Frames.Values) frame.LexicalScope = null;
        foreach (var work in state.Agenda) work.LexicalScope = null;
    }
    internal static bool Present(NativeState state) => state.LexicalScopes is not null || state.Frames.Values.Any(f => f.LexicalScope is not null) || state.Agenda.Any(w => w.LexicalScope is not null);
    internal static bool Within(NativeState state, string frame, string ancestor)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (string? id = frame; id is not null && state.Frames.TryGetValue(id, out var f); id = f.Parent)
        {
            if (!seen.Add(id)) throw new InvalidOperationException("Lexical scope frame ancestry is cyclic.");
            if (id == ancestor) return true;
        }
        return false;
    }
    internal static LexicalResource Accessible(NativeState state, string frame, string id)
    {
        if (state.LexicalScopes?.GetValueOrDefault(id) is not { } scope || !Within(state, frame, scope.Owner))
            throw new InvalidOperationException("Lexical scope is missing or inaccessible.");
        return scope;
    }
    internal static void Validate(NativeState state)
    {
        foreach (var (id, scope) in state.LexicalScopes ?? [])
        {
            if (string.IsNullOrEmpty(id) || scope is null || string.IsNullOrEmpty(scope.Owner) || !state.Frames.ContainsKey(scope.Owner) || scope.Values is null)
                throw new InvalidOperationException("Lexical scope owner or values are missing.");
            var seen = new HashSet<string>(StringComparer.Ordinal) { id };
            for (var parent = scope.Parent; parent is not null; parent = Accessible(state, scope.Owner, parent).Parent)
                if (!seen.Add(parent)) throw new InvalidOperationException("Lexical scope ancestry is cyclic.");
        }
        foreach (var f in state.Frames.Values)
            if (f.LexicalScope is { } id)
            {
                // Only a scheduled child receives a reference, accessible from its live scheduling parent.
                if (f.Parent is null || state.LexicalScopes?.GetValueOrDefault(id)?.Owner == f.Id)
                    throw new InvalidOperationException("Invalid lexical scope frame reference.");
                _ = Accessible(state, f.Parent, id);
            }
        foreach (var w in state.Agenda)
            if (w.LexicalScope is { } id)
            {
                if (w.Resume || w.Parent is null) throw new InvalidOperationException("Invalid lexical scope work reference.");
                _ = Accessible(state, w.Parent, id);
            }
    }
}

internal sealed partial class Burst
{
    internal LexicalScopeInfo LexicalScopeInfo(Frame owner, string id)
    {
        var resource = LexicalScopes.Accessible(_s, owner.Id, id);
        return new(resource.Owner, resource.Parent);
    }
    internal string[] OwnedLexicalScopes(Frame owner) => (_s.LexicalScopes ?? []).Where(p => p.Value.Owner == owner.Id).Select(p => p.Key).ToArray();
    internal string CreateLexicalScope(Frame owner, IReadOnlyDictionary<string, JsonNode?> values, string? parent)
    {
        if (!_s.Frames.ContainsKey(owner.Id)) throw new InvalidOperationException("Lexical scope owner is not live.");
        if (parent is not null) _ = LexicalScopes.Accessible(_s, owner.Id, parent);
        // Clone before allocating/mutating the checkpoint, including values with nested mutable JSON.
        var declared = values.ToDictionary(p => p.Key, p => p.Value?.DeepClone(), StringComparer.Ordinal);
        var id = NewId("s");
        (_s.LexicalScopes ??= new(StringComparer.Ordinal)).Add(id, new(owner.Id, parent, declared));
        return id;
    }
    internal void ReleaseLexicalScope(Frame owner, string id)
    {
        var scope = LexicalScopes.Accessible(_s, owner.Id, id);
        if (scope.Owner != owner.Id) throw new InvalidOperationException("Only the lexical scope owner can release it.");
        if (_s.LexicalScopes!.Values.Any(s => s.Parent == id) || _s.Frames.Values.Any(f => f.LexicalScope == id) || _s.Agenda.Any(w => w.LexicalScope == id))
            throw new InvalidOperationException("Lexical scope still has children or work.");
        RemoveLexicalScope(id);
    }
    private void RemoveLexicalScope(string id)
    {
        _s.LexicalScopes!.Remove(id);
        if (_s.LexicalScopes.Count == 0) _s.LexicalScopes = null;
    }
    private void DisposeLexicalScopes(string owner)
    {
        if (_s.LexicalScopes is null) return;
        var owned = _s.LexicalScopes.Where(p => p.Value.Owner == owner).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        while (owned.Count != 0)
        {
            var leaves = owned.Where(id => !_s.LexicalScopes!.Values.Any(s => s.Parent == id)).ToArray();
            if (leaves.Length == 0 || leaves.Any(id => _s.Frames.Values.Any(f => f.LexicalScope == id) || _s.Agenda.Any(w => w.LexicalScope == id)))
                throw new InvalidOperationException("Removed owner retains lexical scope consumers.");
            foreach (var id in leaves) { RemoveLexicalScope(id); owned.Remove(id); }
        }
    }
    private IEnumerable<Dictionary<string, JsonNode?>> VisibleScopes(Frame? frame) => VisibleScopeEntries(frame).Select(entry => entry.Values);

    /// <summary>
    /// The scopes a frame sees, innermost first, each with where it is: <c>f:{frame}/</c> for a frame's own variables,
    /// <c>s:{scope}/</c> for a lexical scope's. A variable's location is that prefix and its name (#6796).
    /// </summary>
    private IEnumerable<(string At, Dictionary<string, JsonNode?> Values)> VisibleScopeEntries(Frame? frame)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (; frame is not null; frame = ParentOf(frame))
        {
            if (frame.LiveScope is { } live) yield return ($"f:{frame.Id}/", live);
            if (frame.Scope is { } local) yield return ($"f:{frame.Id}/", local);
            // An executing intrinsic/leaf is not stored as a live frame; its scheduled parent owns access.
            var access = _s.Frames.ContainsKey(frame.Id) ? frame.Id : frame.Parent ?? frame.Id;
            foreach (var entry in LexicalEntries(access, frame.LexicalScope, seen)) yield return entry;
            if (ClosesAt(frame)) yield break;     // a GraphActivity's body sees nothing outside its boundary
        }
    }

    /// <summary>Whether this frame is a GraphActivity's body: its parent is the boundary.</summary>
    private bool ClosesAt(Frame frame) => ParentOf(frame) is { } parent && _wf.Nodes[parent.Node].Type == typeof(GraphActivity);

    /// <summary>The variables of the nearest GraphActivity whose body this frame is in, or null outside every one.</summary>
    private Dictionary<string, JsonNode?>? BodyScope(Frame? frame) => BodyScopeEntry(frame)?.Values;

    private (string At, Dictionary<string, JsonNode?> Values)? BodyScopeEntry(Frame? frame)
    {
        for (; frame is not null; frame = ParentOf(frame))
            if (ClosesAt(frame) && frame.LexicalScope is { } scope)
                return ($"s:{scope}/", LexicalScopes.Accessible(_s, frame.Parent!, scope).Values);
        return null;
    }

    private IEnumerable<Dictionary<string, JsonNode?>> LexicalValues(string frame, string? scope, HashSet<string> seen) =>
        LexicalEntries(frame, scope, seen).Select(entry => entry.Values);

    private IEnumerable<(string At, Dictionary<string, JsonNode?> Values)> LexicalEntries(string frame, string? scope, HashSet<string> seen)
    {
        for (var id = scope; id is not null && seen.Add(id);)
        {
            var resource = LexicalScopes.Accessible(_s, frame, id);
            yield return ($"s:{id}/", resource.Values);
            id = resource.Parent;
        }
    }

    internal JsonNode? EvaluateInScope(Frame owner, Binding binding, string lexicalScope, bool closed = false)
    {
        // Refuse an invalid handle even if this binding never reads a variable.
        _ = LexicalScopes.Accessible(_s, owner.Id, lexicalScope);
        return Evaluate(binding, new CompositeReadScope(this, owner, lexicalScope, closed));
    }

    internal JsonNode? ReadInScope(Frame owner, string lexicalScope, string name, bool closed = false)
    {
        foreach (var (at, values) in LexicalEntries(owner.Id, lexicalScope, new(StringComparer.Ordinal)))
            if (values.TryGetValue(name, out var value)) { NoteRead(owner, at + name, value); return value; }
        return closed ? null : Read(owner, name);
    }
}

/// <summary>What a composite reads in one of its lexical scopes; closed, nothing outside that scope's chain.</summary>
internal sealed class CompositeReadScope(Burst burst, Frame owner, string lexicalScope, bool closed = false) : IScope, IVisibleScope
{
    internal Frame Owner => owner;

    public IReadOnlyDictionary<string, JsonNode?> Visible() => burst.VisibleInScope(owner, lexicalScope, closed);
    public JsonNode? Variable(string name) => burst.ReadInScope(owner, lexicalScope, name, closed);
    public JsonNode? Result(string node) => burst.Result(node, owner);
}

/// <summary>What a binding reads from a set of values alone: a GraphActivity input's default sees the inputs given so far.</summary>
internal sealed class ValuesScope(Burst burst, Frame owner, IReadOnlyDictionary<string, JsonNode?> values) : IScope, IVisibleScope
{
    public IReadOnlyDictionary<string, JsonNode?> Visible() => new VisibleValues([values]);
    public JsonNode? Variable(string name) => values.GetValueOrDefault(name);
    public JsonNode? Result(string node) => burst.Result(node, owner);
}

public sealed partial class CompositeContext
{
    internal JsonNode? EvaluateInScope(Binding binding, string lexicalScope, bool closed = false) => _burst.EvaluateInScope(_frame, binding, lexicalScope, closed);
    internal JsonNode? EvaluateOver(Binding binding, IReadOnlyDictionary<string, JsonNode?> values) => _burst.Evaluate(binding, new ValuesScope(_burst, _frame, values));
    internal LexicalScopeInfo LexicalScopeInfo(string scope) => _burst.LexicalScopeInfo(_frame, scope);
    internal string[] OwnedLexicalScopes() => _burst.OwnedLexicalScopes(_frame);
    internal string CreateLexicalScope(IReadOnlyDictionary<string, JsonNode?> values, string? parent = null) => _burst.CreateLexicalScope(_frame, values, parent);
    internal string ScheduleInScope(Node child, string scope, string? tag = null) => _burst.Schedule(_frame, child, tag, null, scope);
    internal void ReleaseLexicalScope(string scope) => _burst.ReleaseLexicalScope(_frame, scope);
}
