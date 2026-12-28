namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>Immutable filters; AccessBinding is caller authorization context for token binding, never authority.</summary>
internal sealed record RuntimeHistoryQuery : RuntimeStorePageRequest
{
    public RuntimeHistoryQuery(string workflowExecutionId, int limit = DefaultLimit, string? continuationToken = null,
        string? activityExecutionId = null, bool includeDescendants = false, string? name = null, string? search = null, string? accessBinding = null)
        : base(limit, continuationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);
        if (search?.Length > 256) throw new ArgumentException("History search is limited to 256 characters.", nameof(search));
        if (includeDescendants && activityExecutionId is null) throw new ArgumentException("Descendant scope requires an activity execution.", nameof(includeDescendants));
        WorkflowExecutionId = workflowExecutionId; ActivityExecutionId = activityExecutionId; IncludeDescendants = includeDescendants;
        Name = name; Search = search; AccessBinding = accessBinding;
    }
    public string WorkflowExecutionId { get; }
    public string? ActivityExecutionId { get; }
    public bool IncludeDescendants { get; }
    public string? Name { get; }
    public string? Search { get; }
    public string? AccessBinding { get; }
}
