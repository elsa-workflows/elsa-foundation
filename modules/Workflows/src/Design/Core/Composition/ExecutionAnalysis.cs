using System.Collections.ObjectModel;
using Elsa.Activities.Composition;
using Elsa.Primitives.Models;

namespace Elsa.Workflows.Design.Core.Composition;

public sealed record Evidence(string Path, Fact Fact, bool Conflict = false);
public sealed record Assessment(
    string Key, Fact Intrinsic, Answer Effective, IReadOnlyList<Evidence> Evidence,
    IReadOnlyList<Claim> Claims)
{
    public bool HasConflict => Evidence.Any(item => item.Conflict);
}

/// <summary>Portable results for the participating subtree. Never serialize the authored inputs or delegates.</summary>
public sealed record Inspection(
    string Path, ActivityVersionKey? Activity, IReadOnlyDictionary<string, Assessment> Results,
    IReadOnlyList<Inspection> Children)
{
    public string? Slot { get; init; }
    public string? NodeId { get; init; }
}

/// <summary>Null means the execution relationship is unknown. An empty list means no child participates.</summary>
public delegate IReadOnlyList<Occurrence>? ParticipatingChildren(Occurrence parent);

public sealed class ExecutionAnalysis
{
    private readonly ParticipatingChildren _children;
    private readonly IReadOnlyDictionary<(ActivityVersionKey, string), Func<Occurrence, Resolution>> _policies;

    internal ExecutionAnalysis(ParticipatingChildren children, BooleanCharacteristic[] definitions,
        IReadOnlyDictionary<(ActivityVersionKey, string), Func<Occurrence, Resolution>> policies,
        IReadOnlyList<RejectedDeclaration> rejected)
    {
        _children = children;
        _policies = policies;
        Definitions = Array.AsReadOnly(definitions);
        Rejected = rejected;
    }

    public IReadOnlyList<BooleanCharacteristic> Definitions { get; }
    public IReadOnlyList<RejectedDeclaration> Rejected { get; }

    public IReadOnlyDictionary<string, Assessment> Analyze(Occurrence root) => Inspect(root).Results;

    public Inspection Inspect(Occurrence root) => Inspect(root, new(ReferenceEqualityComparer.Instance));

    // A validation pass can ask about overlapping subtrees and several policies on one slot.
    // Share evidence for those occurrences only within that pass.
    internal Inspection Inspect(Occurrence root, Dictionary<Occurrence, Inspection> resultsByOccurrence)
    {
        if (resultsByOccurrence.TryGetValue(root, out var cached)) return cached;
        var participants = root.IncompleteReason is null ? _children(root) : null;
        var nested = participants?.Select(child => Inspect(child, resultsByOccurrence)).ToArray();
        var results = Definitions.ToDictionary(rule => rule.Key, rule => Combine(root, rule, nested), StringComparer.Ordinal);
        return resultsByOccurrence[root] = new(root.Path, root.Contract, new ReadOnlyDictionary<string, Assessment>(results),
            Array.AsReadOnly(nested ?? [])) { NodeId = root.Node.NodeId, Slot = root.Slot };
    }

    private Resolution Resolve(Occurrence node, string key)
    {
        if (node.Contract is null)
            return new(new(Answer.Unknown, "Unresolved activity version."), []);
        if (node.Node.ExecutionPlacement == ActivityExecutionPlacement.Background)
        {
            if (key == new MayRunInBackground().Key)
                return new(new(Answer.Yes, "This step requests background execution."), []);
            if (key == new ReplaySafe().Key)
                return new(new(Answer.No, "Background work requires a separate committed attempt."), []);
        }
        if (node.Node.ExecutionPlacement != ActivityExecutionPlacement.Inline && key == MaySuspend.Id)
            return new(new(Answer.Unknown, "Background execution has no inline guarantee."), []);
        return _policies.TryGetValue((node.Contract, key), out var inspect)
            ? inspect(node)
            : new(new(Answer.Unknown, "No authoritative declaration for this version."), []);
    }

    private Assessment Combine(Occurrence node, BooleanCharacteristic rule, Inspection[]? nested)
    {
        var intrinsic = Resolve(node, rule.Key);
        var evidence = new List<Evidence>();
        if (intrinsic.Fact.Value == Answer.Unknown || intrinsic.Fact.Value == rule.Decisive)
            evidence.Add(new(node.Path, intrinsic.Fact, intrinsic.Conflict));

        var contributions = new List<Answer> { intrinsic.Fact.Value };
        if (nested is null)
        {
            contributions.Add(Answer.Unknown);
            evidence.Add(new(node.Path, new(Answer.Unknown,
                node.IncompleteReason ?? "No execution relationship declared for this structure.")));
        }
        else
        {
            foreach (var child in nested)
            {
                var result = child.Results[rule.Key];
                contributions.Add(result.Effective);
                evidence.AddRange(result.Evidence);
            }
        }

        return new(rule.Key, intrinsic.Fact, rule.Combine(contributions), evidence.AsReadOnly(), intrinsic.Claims);
    }
}
