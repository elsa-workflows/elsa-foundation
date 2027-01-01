namespace Innovation.ActivityComposition;

public enum Answer { Unknown, No, Yes }

public sealed record Fact(Answer Value, string Reason);
public sealed record Evidence(string Path, Fact Fact);
public sealed record Assessment(string Key, Fact Intrinsic, Answer Effective, IReadOnlyList<Evidence> Evidence);

/// <summary>For existential questions a single possible occurrence suffices. Missing evidence cannot prove absence.</summary>
public abstract class AnyCharacteristic
{
    public abstract string Key { get; }
    public abstract Fact Inspect(Occurrence occurrence);

    public Answer Combine(IEnumerable<Answer> answers)
    {
        var result = Answer.No;
        foreach (var answer in answers)
        {
            if (answer == Answer.Yes) return Answer.Yes;
            if (answer == Answer.Unknown) result = Answer.Unknown;
        }
        return result;
    }
}

/// <summary>Null means the execution relationship is unknown. An empty list means no child participates.</summary>
public delegate IReadOnlyList<Occurrence>? ParticipatingChildren(Occurrence parent);

/// <summary>Analysis follows execution, while the shared projection preserves the complete authored tree.</summary>
public sealed class ExecutionAnalysis(ParticipatingChildren children, params AnyCharacteristic[] characteristics)
{
    private readonly Dictionary<string, AnyCharacteristic> _rules =
        characteristics.ToDictionary(rule => rule.Key, StringComparer.Ordinal);

    public IReadOnlyDictionary<string, Assessment> Analyze(Occurrence root)
    {
        var participants = root.IncompleteReason is null ? children(root) : null;
        var nested = participants?.Select(Analyze).ToArray();
        return _rules.ToDictionary(pair => pair.Key, pair => Combine(root, pair.Value, nested), StringComparer.Ordinal);
    }

    private static Assessment Combine(Occurrence node, AnyCharacteristic rule,
        IReadOnlyDictionary<string, Assessment>[]? nested)
    {
        var intrinsic = node.TypeKey is null
            ? new Fact(Answer.Unknown, "Unresolved activity version.")
            : rule.Inspect(node);
        var evidence = new List<Evidence>();
        if (intrinsic.Value != Answer.No)
            evidence.Add(new(node.Path, intrinsic));

        var contributions = new List<Answer> { intrinsic.Value };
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
                var result = child[rule.Key];
                contributions.Add(result.Effective);
                evidence.AddRange(result.Evidence);
            }
        }

        return new(rule.Key, intrinsic, rule.Combine(contributions), evidence.AsReadOnly());
    }
}
