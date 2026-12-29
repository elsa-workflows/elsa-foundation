using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Proposals;

public sealed record AssistantActionProposal(
    string Id,
    string SessionId,
    string? MessageId,
    string CapabilityId,
    string Kind,
    string Title,
    string Summary,
    AssistantRisk Risk,
    string? BaseRevision,
    IReadOnlyCollection<AssistantActionChange> Changes,
    IReadOnlyCollection<JsonElement> Operations,
    IReadOnlyCollection<string> Risks,
    string? Rollback,
    IReadOnlyCollection<string> RequiredPermissions,
    string? ResourceType,
    string? ResourceId,
    bool RequiresApproval,
    AssistantActionProposalStatus Status,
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
                throw new JsonException("An assistant proposal operation must be a JSON object.");
            snapshot.Add(value.Clone());
        }
        return snapshot.AsReadOnly();
    }

    public AssistantPreparedToolInvocation? PreparedInvocation { get; init; }
    public AssistantResourceTarget? ResourceTarget => PreparedInvocation?.Target;
    public string? ResultRendererId { get; init; }
    public AssistantPayload? Result { get; init; }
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
    public AssistantOwnerResolution? OwnerResolution { get; init; }
}

public enum AssistantActionProposalStatus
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

public sealed record AssistantActionChange(
    string Path,
    string ChangeType,
    string Summary);
