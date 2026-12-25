using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>The activity executions one read of a run's journal found, in the order they ran.</summary>
internal sealed class RunActivities(IEnumerable<ActivityExecutionInspectionProjection> executions)
{
    private readonly ActivityExecutionInspectionProjection[] _executions =
        [.. executions.OrderBy(x => x.ExecutionSequence).ThenBy(x => x.ActivityExecutionId, StringComparer.Ordinal)];

    internal ActivityExecutionInspectionProjection? Find(string activityExecutionId) =>
        _executions.FirstOrDefault(x => x.ActivityExecutionId == activityExecutionId);

    internal ActivityExecutionBrowsePage Browse(ActivityExecutionBrowseQuery query)
    {
        var parents = _executions.ToDictionary(x => x.ActivityExecutionId, x => x.ParentActivityExecutionId, StringComparer.Ordinal);
        var matches = _executions.Where(x =>
            (query.ExecutableNodeId is null || x.ExecutableNodeId == query.ExecutableNodeId) &&
            (query.ParentActivityExecutionId is null || x.ParentActivityExecutionId == query.ParentActivityExecutionId) &&
            (query.AncestorActivityExecutionId is null || IsDescendant(x))).ToArray();
        var anchor = query.AnchorActivityExecutionId is null ? -1 : Array.FindIndex(matches, x => x.ActivityExecutionId == query.AnchorActivityExecutionId);
        if (query.AnchorActivityExecutionId is not null && anchor < 0)
            return new(matches.LongLength, 0, []);
        var offset = query.Offset ?? (anchor >= 0 ? anchor / query.Limit * query.Limit : Math.Max(0, matches.LongLength - query.Limit));
        var items = matches.Skip((int)Math.Min(offset, int.MaxValue)).Take(query.Limit).Select((x, index) =>
        {
            var position = offset + index;
            return new ActivityExecutionBrowseEntry(ActivityExecutionInspectionSummaryProjection.FromProjection(x), position + 1,
                position > 0 ? matches[(int)position - 1].ActivityExecutionId : null,
                position + 1 < matches.LongLength ? matches[(int)position + 1].ActivityExecutionId : null);
        }).ToArray();
        return new(matches.LongLength, offset, items);

        bool IsDescendant(ActivityExecutionInspectionProjection execution)
        {
            if (!parents.ContainsKey(query.AncestorActivityExecutionId)) return false;
            var visited = new HashSet<string>(StringComparer.Ordinal) { execution.ActivityExecutionId };
            for (var parent = execution.ParentActivityExecutionId; parent is not null && visited.Add(parent); parent = parents.GetValueOrDefault(parent))
                if (parent == query.AncestorActivityExecutionId) return true;
            return false;
        }
    }
}
