using System.Text.Json.Serialization;

namespace Elsa.Workflows.Design.Persistence.Core.Contracts;

/// <summary>The committed identities and initial definition timestamps from a create operation.</summary>
public sealed record WorkflowDefinitionCreated(string DefinitionId, string DraftId)
{
    /// <summary>The persisted creation timestamp; default for legacy receipts that did not record timestamps.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>The persisted modification timestamp at creation; default for legacy receipts that did not record timestamps.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DateTimeOffset LastModifiedAt { get; init; }
}

/// <summary>The authoritative identity and semantic version produced by adding a workflow version.</summary>
public sealed record WorkflowDefinitionVersionAdded(
    string DefinitionId,
    string VersionId,
    string Version);
