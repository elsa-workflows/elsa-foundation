using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows.Design.Core.Composition;

/// <summary>One enclosing authoring scope, from the root to the insertion slot. Omit siblings and layout.</summary>
public sealed record PlacementScope(ActivityNode Owner, string Property);

public sealed record PlacementFilter(string Key, string Name);
public sealed record PlacementAnswer(string Key, string Answer);
public sealed record PlacementDecision(string NodeId, string Status, string? Reason, IReadOnlyList<PlacementAnswer> Answers);
public sealed record PlacementReport(IReadOnlyList<PlacementFilter> Filters, IReadOnlyList<string> Requirements,
    IReadOnlyList<PlacementDecision> Decisions);

/// <summary>Advisory analysis of configured candidates. Always validate the actual authored graph separately.</summary>
public interface IActivityPlacement
{
    Task<PlacementReport> EvaluateAsync(IReadOnlyList<PlacementScope> path, IReadOnlyList<ActivityNode> candidates,
        CancellationToken cancellationToken = default);
}
