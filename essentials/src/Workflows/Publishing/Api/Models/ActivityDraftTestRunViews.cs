using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Mediator.Core.Contracts;

namespace Elsa.Workflows.Publishing.Api.Models;

public sealed record ActivityDraftTestRunInput(string State,
    [property: JsonConverter(typeof(ActivityTestRunInputValueConverter)), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Value = null);

internal sealed class ActivityTestRunInputValueConverter : JsonConverter<JsonElement?>
{
    public override bool HandleNull => true;

    public override JsonElement? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        JsonElement.ParseValue(ref reader);

    public override void Write(Utf8JsonWriter writer, JsonElement? value, JsonSerializerOptions options)
    {
        if (value is { } element) element.WriteTo(writer);
        else writer.WriteNullValue();
    }
}

public sealed record StartActivityDraftTestRun(
    [property: JsonIgnore] string DraftId,
    long ExpectedRevision,
    string IdempotencyKey,
    IReadOnlyDictionary<string, ActivityDraftTestRunInput>? Inputs = null,
    string? CorrelationId = null) : IRequest<ActivityDraftTestRunView>;

public sealed record StartActivityVersionTestRun(
    [property: JsonIgnore] string VersionId,
    string IdempotencyKey,
    IReadOnlyDictionary<string, ActivityDraftTestRunInput>? Inputs = null,
    string? CorrelationId = null) : IRequest<ActivityDraftTestRunView>;

public sealed record ActivityDraftTestRunView(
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

public sealed record ActivityDraftTestRunFailureView(
    string Kind,
    string Code,
    string Message,
    IReadOnlyList<Elsa.Activities.Design.Core.Models.ActivityDiagnostic> Diagnostics);

public sealed record ActivityDraftTestRunExpirationView(
    DateTimeOffset SourceReferenceExpiresAt,
    bool SourceReferenceExpired,
    bool SourceReferenceRetained,
    string EvidenceRetention,
    DateTimeOffset? EvidenceExpiresAt,
    bool EvidenceRetained,
    DateTimeOffset? RunExpiresAt,
    bool RunStillActive,
    DateTimeOffset ReceiptExpiresAt);

public sealed record ActivityDraftTestRunCancellationView(
    bool CapabilityAdvertised,
    bool Available,
    string Status,
    string? Reason);

public sealed record GetActivityDraftTestRun(
    [property: JsonIgnore] string TestRunId) : IRequest<ActivityDraftTestRunView>;

public sealed record GetActivityDraftTestRunByIdempotencyKey(
    [property: JsonIgnore] string DraftId,
    [property: JsonIgnore] string IdempotencyKey) : IRequest<ActivityDraftTestRunView>;

public sealed record GetActivityVersionTestRunByIdempotencyKey(
    [property: JsonIgnore] string VersionId,
    [property: JsonIgnore] string IdempotencyKey) : IRequest<ActivityDraftTestRunView>;

public sealed record CancelActivityDraftTestRun(
    [property: JsonIgnore] string TestRunId) : IRequest<ActivityDraftTestRunView>;
