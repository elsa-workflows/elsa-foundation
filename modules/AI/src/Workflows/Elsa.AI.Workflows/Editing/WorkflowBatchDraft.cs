using Elsa.Activities.Design.Core.Models;
using Elsa.AI.Workflows.Drafts;
using Elsa.AI.Workflows.Versions;

namespace Elsa.AI.Workflows.Editing;

/// <summary>
/// The working draft as it will be after the operations checked so far, so that a later operation can build on an earlier one.
/// It only exists to check a batch; the editor changes the real draft.
/// </summary>
internal sealed class WorkflowBatchDraft
{
    private readonly Dictionary<string, WorkflowBatchNode> _nodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reservedIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _removed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WorkflowBatchAdd> _refs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pendingRoots = new(StringComparer.Ordinal);
    private string? _root;

    public WorkflowBatchDraft(IEnumerable<WorkflowAssistantNode> structure, WorkflowAssistantSnapshot snapshot, IEnumerable<ActivityAuthoringCatalogEntry> entries)
    {
        var byVersion = entries.GroupBy(entry => entry.ActivityVersionId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var item in structure)
            _nodes[item.Id] = new(item.Id, item.DisplayName, item.ActivityVersionId, item.ParentId, item.Slot, false)
            {
                Slots = item.Slots, Entry = byVersion.GetValueOrDefault(item.ActivityVersionId)
            };
        _root = _nodes.Values.SingleOrDefault(node => node.ParentId is null)?.Id;
        _reservedIds.UnionWith(_nodes.Keys);
        // Ids the document still holds in its side tables (layout, presentation) are never reused for a new node either.
        _reservedIds.UnionWith(snapshot.ReservedIds);
        Connections = snapshot.Graph.Connections
            .Select(edge => new WorkflowBatchConnection(edge.Source, edge.Target, WorkflowVersionStructure.NormalizePort(edge.SourcePort))).ToList();
    }

    public List<WorkflowBatchConnection> Connections { get; }

    /// <summary>The first activity that was added at the root scope and not made the root since.</summary>
    public WorkflowBatchAdd? FindPendingRoot() => _pendingRoots.FirstOrDefault() is { } id ? _refs[id] : null;

    public bool IsPendingRoot(string id) => _pendingRoots.Contains(id);

    /// <summary>Whether a new activity can't have this id: an existing, a removed or an added one has it.</summary>
    public bool IsTaken(string id) => _reservedIds.Contains(id) || _refs.ContainsKey(id);

    public bool IsOccupied(string containerId, string slot) =>
        _nodes.Values.Any(node => node.ParentId == containerId && node.Slot == slot && !_removed.Contains(node.Id));

    public WorkflowBatchNode Get(string id) => _nodes[id];

    /// <param name="parentId">The container, or null for an activity that a following <c>set-root</c> makes the root.</param>
    public void Add(WorkflowBatchAdd add, ActivityAuthoringCatalogEntry entry, string? parentId)
    {
        _nodes[add.Ref] = new(add.Ref, entry.DisplayName, entry.ActivityVersionId, parentId, parentId is null ? null : add.Slot, true) { Entry = entry };
        _refs[add.Ref] = add;
        if (parentId is null)
            _pendingRoots.Add(add.Ref);
    }

    /// <summary>Makes the pending root the root and removes what was under the old one. True when there was an old one.</summary>
    public bool InstallRoot(string id)
    {
        _pendingRoots.Remove(id);
        var replaces = _root is not null;
        if (replaces)
        {
            _removed.UnionWith(_nodes.Keys.Where(node => node != id));
            Connections.Clear();
        }
        _root = id;
        return replaces;
    }

    /// <summary>Removes the activity, everything inside it and their connections. Returns how many activities were inside.</summary>
    public int Remove(string id)
    {
        var subtree = Subtree(id);
        _removed.UnionWith(subtree);
        Connections.RemoveAll(edge => subtree.Contains(edge.Source) || subtree.Contains(edge.Target));
        return subtree.Count - 1;
    }

    /// <summary>The activity that the operation names. Never guesses: an unknown or ambiguous name refuses the batch.</summary>
    public WorkflowBatchNode Resolve(WorkflowBatchOperation operation, WorkflowBatchActivityReference reference)
    {
        if (reference.Ref is { } added)
        {
            if (!_refs.ContainsKey(added))
                throw WorkflowBatchRefusedException.Reference(operation, $"ref '{added}' names no earlier add in this batch. A ref resolves only after the add that creates it.");
            if (_removed.Contains(added))
                throw WorkflowBatchRefusedException.Reference(operation, $"ref '{added}' was removed by an earlier operation.");
            if (_pendingRoots.Contains(added))
                throw WorkflowBatchRefusedException.Reference(operation, $"ref '{added}' is a root candidate; operate on it only after the set-root that installs it.");
            return _nodes[added];
        }
        if (reference.Id is { } id)
        {
            if (_refs.ContainsKey(id))
                throw WorkflowBatchRefusedException.Reference(operation, $"'{id}' is a ref of this batch; address it as {{\"ref\": \"{id}\"}}.");
            if (_removed.Contains(id))
                throw WorkflowBatchRefusedException.Reference(operation, $"'{id}' was removed by an earlier operation of this batch.");
            return _nodes.TryGetValue(id, out var node)
                ? node
                : throw WorkflowBatchRefusedException.Reference(operation, $"no activity has the id '{id}' in the working draft.");
        }
        var name = reference.Name!;
        var candidates = _nodes.Values.Where(node => !node.Added && !_removed.Contains(node.Id)
            && string.Equals(node.DisplayName.Trim(), name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length == 1) return candidates[0];
        if (candidates.Length == 0)
            throw WorkflowBatchRefusedException.Clarify(operation, $"no activity is named '{name}'. Ask the user which activity is meant.");
        throw WorkflowBatchRefusedException.Clarify(operation, $"'{name}' matches {candidates.Length} activities: " +
            string.Join("; ", candidates.Take(12).Select(candidate => $"'{candidate.Id}' at {ScopePath(candidate.Id)}")) +
            ". Ask the user which one is meant, then address it by id.");
    }

    /// <summary>The container that holds the slot an activity is added to. The path must lead to it from the root, without gaps.</summary>
    public WorkflowBatchNode ResolveScope(WorkflowBatchAdd add)
    {
        WorkflowBatchNode? previous = null;
        for (var position = 0; position < add.ScopePath.Count; position++)
        {
            var segment = add.ScopePath[position];
            var reference = _refs.ContainsKey(segment) ? new WorkflowBatchActivityReference(null, segment, null) : new WorkflowBatchActivityReference(segment, null, null);
            var node = Resolve(add, reference);
            if (position == 0 && node.Id != _root)
                throw WorkflowBatchRefusedException.Reference(add, $"'scopePath' must start at the root '{_root ?? "(none)"}'; '{segment}' is not the root.");
            if (previous is not null && node.ParentId != previous.Id)
                throw WorkflowBatchRefusedException.Reference(add, $"'scopePath' is not a containment chain: '{segment}' is not inside '{previous.Id}'.");
            previous = node;
        }
        return previous!;
    }

    /// <summary>Where the activity is, for a message.</summary>
    public string ScopePath(string? id)
    {
        if (id is null) return "the root scope";
        var chain = new List<string>();
        for (var current = _nodes.GetValueOrDefault(id); current is not null && chain.Count <= _nodes.Count; current = current.ParentId is null ? null : _nodes.GetValueOrDefault(current.ParentId))
            chain.Add(current.Label);
        chain.Reverse();
        return string.Join(" / ", chain);
    }

    private HashSet<string> Subtree(string id)
    {
        var result = new HashSet<string>(StringComparer.Ordinal) { id };
        bool grew;
        do
        {
            grew = false;
            foreach (var node in _nodes.Values)
                if (node.ParentId is not null && result.Contains(node.ParentId) && result.Add(node.Id)) grew = true;
        } while (grew);
        return result;
    }
}

/// <param name="Slot">The slot of the parent it is in.</param>
/// <param name="Added">Whether this batch adds it.</param>
internal sealed record WorkflowBatchNode(string Id, string DisplayName, string ActivityVersionId, string? ParentId, string? Slot, bool Added)
{
    /// <summary>Its slots; none for an added activity, because the catalog doesn't tell them.</summary>
    public IReadOnlyList<WorkflowAssistantSlot> Slots { get; init; } = [];

    /// <summary>Null when the catalog doesn't list the version.</summary>
    public ActivityAuthoringCatalogEntry? Entry { get; init; }

    public string Label => $"'{WorkflowBatchText.Clip(DisplayName, 80)}' [{Id}]";
}

internal sealed record WorkflowBatchConnection(string Source, string Target, string SourcePort);
