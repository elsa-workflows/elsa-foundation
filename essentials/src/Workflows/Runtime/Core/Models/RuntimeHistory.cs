using System.Text.Json.Serialization;

namespace Elsa.Workflows.Runtime.Core.Models;

public enum RuntimeHistoryAuthority { Unspecified, CommittedTransition, DeliveryObservation }

/// <summary>Immutable capture policy pinned before a new execution is admitted; absence means legacy uncaptured work.</summary>
public sealed record RuntimeHistoryCapturePolicy
{
    [JsonConstructor]
    public RuntimeHistoryCapturePolicy(string policyId, int version, bool required, IReadOnlyList<string> supportedKinds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyId);
        ArgumentNullException.ThrowIfNull(supportedKinds);
        if (version <= 0) throw new ArgumentOutOfRangeException(nameof(version));
        if (supportedKinds.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("History kinds cannot be blank.", nameof(supportedKinds));
        PolicyId = policyId; Version = version; Required = required;
        SupportedKinds = Array.AsReadOnly(supportedKinds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
    }
    public string PolicyId { get; }
    public int Version { get; }
    public bool Required { get; }
    public IReadOnlyList<string> SupportedKinds { get; }
}

public sealed record RuntimeHistoryCausation(string? HistoryEventId = null, string? WorkflowExecutionId = null,
    string? DeliveryId = null, string? CommandId = null, string? SchedulerWorkItemId = null);

public sealed record RuntimeHistoryHead(string WorkflowExecutionId, long FirstSequence, long LastSequence,
    string LastPhysicalCommitId, DateTimeOffset LastCommittedAt, RuntimeHistoryCapturePolicy Policy,
    bool CapturedFromStart, bool HasGaps, long PurgedThroughSequence);

/// <summary>Immutable filters; AccessBinding is caller authorization context for token binding, never authority.</summary>
public sealed record RuntimeHistoryQuery : RuntimeStorePageRequest
{
    public RuntimeHistoryQuery(string workflowExecutionId, int limit = DefaultLimit, string? continuationToken = null,
        string? activityExecutionId = null, bool includeDescendants = false, string? bookmarkId = null,
        RuntimeHistoryEventCategory? category = null, string? name = null, string? search = null, string? accessBinding = null)
        : base(limit, continuationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);
        if (search?.Length > 256) throw new ArgumentException("History search is limited to 256 characters.", nameof(search));
        if (includeDescendants && activityExecutionId is null) throw new ArgumentException("Descendant scope requires an activity execution.", nameof(includeDescendants));
        WorkflowExecutionId = workflowExecutionId; ActivityExecutionId = activityExecutionId; IncludeDescendants = includeDescendants;
        BookmarkId = bookmarkId; Category = category; Name = name; Search = search; AccessBinding = accessBinding;
    }
    public string WorkflowExecutionId { get; }
    public string? ActivityExecutionId { get; }
    public bool IncludeDescendants { get; }
    public string? BookmarkId { get; }
    public RuntimeHistoryEventCategory? Category { get; }
    public string? Name { get; }
    public string? Search { get; }
    public string? AccessBinding { get; }
}
