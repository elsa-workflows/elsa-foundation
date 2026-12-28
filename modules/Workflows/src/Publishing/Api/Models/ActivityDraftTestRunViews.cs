using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Serialization.Core;

namespace Elsa.Workflows.Publishing.Api.Models;

internal sealed record ActivityDraftTestRunInput(string State,
    [property: JsonConverter(typeof(NullableJsonElementConverter))]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Value = null);

internal sealed record StartActivityDraftTestRun(
    [property: JsonIgnore] string DraftId,
    long ExpectedRevision,
    string IdempotencyKey,
    IReadOnlyDictionary<string, ActivityDraftTestRunInput>? Inputs = null,
    string? CorrelationId = null);

internal sealed record StartActivityVersionTestRun(
    [property: JsonIgnore] string VersionId,
    string IdempotencyKey,
    IReadOnlyDictionary<string, ActivityDraftTestRunInput>? Inputs = null,
    string? CorrelationId = null);

internal sealed record ActivityDraftTestRunView(
    string TestRunId,
    string DraftId,
    long DraftRevision,
    string? ArtifactId,
    string? SourceReferenceId,
    string? WorkflowExecutionId,
    string? OuterActivityExecutionId,
    string Status,
    string? CommandDispatchStatus,
    string? Reason,
    ActivityDraftTestRunFailureView? Failure,
    ActivityDraftTestRunExpirationView Expiration,
    ActivityDraftTestRunCancellationView Cancellation,
    DateTimeOffset RequestedAt,
    DateTimeOffset UpdatedAt)
{
    public string? SourceVersionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResultStatus { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Outputs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Outcome { get; init; }
}

internal sealed record ActivityDraftTestRunFailureView(
    string Kind,
    string Code,
    string Message,
    IReadOnlyList<Elsa.Activities.Design.Core.Models.ActivityDiagnostic> Diagnostics);

internal sealed record ActivityDraftTestRunExpirationView(
    DateTimeOffset SourceReferenceExpiresAt,
    bool SourceReferenceExpired,
    bool SourceReferenceRetained,
    string EvidenceRetention,
    DateTimeOffset? EvidenceExpiresAt,
    bool EvidenceRetained,
    DateTimeOffset? RunExpiresAt,
    bool RunStillActive,
    DateTimeOffset ReceiptExpiresAt);

internal sealed record ActivityDraftTestRunCancellationView(
    bool CapabilityAdvertised,
    bool Available,
    string Status,
    string? Reason);

internal sealed record GetActivityDraftTestRun(
    [property: JsonIgnore] string TestRunId);

internal sealed record GetActivityDraftTestRunByIdempotencyKey(
    [property: JsonIgnore] string DraftId,
    [property: JsonIgnore] string IdempotencyKey);

internal sealed record GetActivityVersionTestRunByIdempotencyKey(
    [property: JsonIgnore] string VersionId,
    [property: JsonIgnore] string IdempotencyKey);

internal sealed record CancelActivityDraftTestRun(
    [property: JsonIgnore] string TestRunId);
