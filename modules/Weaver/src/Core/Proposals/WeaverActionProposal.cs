using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Weaver.Core.Context;
using Elsa.Weaver.Core.Tools;

namespace Elsa.Weaver.Core.Proposals;

public sealed record WeaverActionProposal(
    string Id,
    string SessionId,
    string? MessageId,
    string CapabilityId,
    string Kind,
    string Title,
    string Summary,
    WeaverRisk Risk,
    string? BaseRevision,
    IReadOnlyCollection<WeaverActionChange> Changes,
    IReadOnlyCollection<JsonElement> Operations,
    IReadOnlyCollection<string> Risks,
    string? Rollback,
    IReadOnlyCollection<string> RequiredPermissions,
    string? ResourceType,
    string? ResourceId,
    bool RequiresApproval,
    WeaverActionProposalStatus Status,
    string? ApprovedBy,
    DateTimeOffset? ApprovedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    private IReadOnlyCollection<JsonElement> _operations = SnapshotOperations(Operations);
    public IReadOnlyCollection<JsonElement> Operations
    {
        get => _operations;
        init => _operations = SnapshotOperations(value);
    }

    private static IReadOnlyCollection<JsonElement> SnapshotOperations(IReadOnlyCollection<JsonElement> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var snapshot = new List<JsonElement>();
        foreach (var value in values)
        {
            if (value.ValueKind != JsonValueKind.Object)
                throw new JsonException("A Weaver proposal operation must be a JSON object.");
            snapshot.Add(value.Clone());
        }
        return snapshot.AsReadOnly();
    }

    public WeaverPreparedToolInvocation? PreparedInvocation { get; init; }
    public WeaverResourceTarget? ResourceTarget => PreparedInvocation?.Target;
    public string? ResultRendererId { get; init; }
    public WeaverPayload? Result { get; init; }
    public string? ResultType => Result?.TypeId ?? PreparedInvocation?.Preview.TypeId;
    /// <summary>
    /// Preview: the session policy revision that was the approval basis when this operation was prepared,
    /// or null when the installed services do not own policy revisions.
    /// </summary>
    public long? PolicyRevision { get; init; }
    /// <summary>
    /// Preview: the owner's statement about an uncertain client operation, or null when none was made. It is not a
    /// receipt: a later truthful receipt still reconciles the operation and supersedes it, and the statement is kept.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeaverOwnerResolution? OwnerResolution { get; init; }
}

public enum WeaverActionProposalStatus
{
    Draft,
    AwaitingApproval,
    Approved,
    Denied,
    Edited,
    Expired,
    Executed,
    Failed,
    Cancelled,
    Executing,
    AwaitingClient,
    Uncertain
}

public sealed record WeaverActionChange(
    string Path,
    string ChangeType,
    string Summary);
