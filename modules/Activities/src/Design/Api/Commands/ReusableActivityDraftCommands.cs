using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Core.Models;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Activities.Design.Api.Commands;

internal sealed record CreateReusableActivityDefinition(
    string Category,
    string DisplayName,
    string? Description,
    ActivityProviderManifest Provider,
    ActivityContractView Contract,
    IReadOnlyList<ActivityLayoutRecord> Layout,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActivityTypeKey = null)
{
    public ActivityNodePresentationPayload? ActivityPresentation { get; init; }
}

internal sealed record PreviewReusableActivityFork(
    [property: JsonIgnore] string DefinitionId,
    string IdempotencyKey,
    string SourceVersionId,
    string Category,
    string DisplayName,
    string? Description,
    string TargetProviderKey,
    string TargetProviderSchemaVersion);

internal sealed record ApplyReusableActivityFork(
    [property: JsonIgnore] string CandidateId,
    string RequestFingerprint,
    string IdempotencyKey);

internal sealed record GetReusableActivityForkStatus(
    [property: JsonIgnore] string IdempotencyKey);

internal sealed record UpdateReusableActivityDefinition(
    [property: JsonIgnore] string DefinitionId,
    string Category,
    string DisplayName,
    string? Description);

internal sealed record ArchiveReusableActivityDefinition([property: JsonIgnore] string DefinitionId);

internal sealed record RestoreReusableActivityDefinition([property: JsonIgnore] string DefinitionId);

internal sealed record CreateReusableActivityDraft(
    [property: JsonIgnore] string DefinitionId,
    string? SourceVersionId,
    ActivityProviderManifest? Provider = null,
    ActivityContractView? Contract = null,
    IReadOnlyList<ActivityLayoutRecord>? Layout = null,
    string? PresentationLabel = null)
{
    public ActivityNodePresentationPayload? ActivityPresentation { get; init; }
}

/// <summary>
/// The wire request for cloning or creating a reusable activity draft.
/// <see cref="Layout"/> is wrapped so MinimalEndpoints treats an omitted body array as absent rather
/// than falling through to an empty query collection.
/// </summary>
internal sealed record CreateReusableActivityDraftRequest(
    [property: JsonIgnore] string DefinitionId,
    string? SourceVersionId,
    ActivityProviderManifest? Provider = null,
    ActivityContractView? Contract = null,
    ActivityLayoutRecordsPayload? Layout = null,
    string? PresentationLabel = null)
{
    public ActivityNodePresentationPayload? ActivityPresentation { get; init; }
}

[JsonConverter(typeof(ActivityLayoutRecordsPayloadJsonConverter))]
internal sealed record ActivityLayoutRecordsPayload(IReadOnlyList<ActivityLayoutRecord> Records);

/// <summary>Preserves omitted versus explicit-empty arrays through endpoint body binding.</summary>
[JsonConverter(typeof(ActivityPresentationPayloadConverter))]
internal sealed record ActivityNodePresentationPayload(IReadOnlyList<ActivityNodePresentationRecord> Records);

internal sealed class ActivityPresentationPayloadConverter : JsonConverter<ActivityNodePresentationPayload>
{
    public override ActivityNodePresentationPayload Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        try
        {
            var records = JsonSerializer.Deserialize<ActivityNodePresentationRecord[]>(ref reader, options)
                ?? throw new JsonException("Activity presentation must be an array.");
            return new(ActivityNodePresentationRecord.NormalizeCollection(records));
        }
        catch (ArgumentException exception) { throw new JsonException(exception.Message, exception); }
    }

    public override void Write(Utf8JsonWriter writer, ActivityNodePresentationPayload value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value.Records, options);
}

internal sealed class ActivityLayoutRecordsPayloadJsonConverter : JsonConverter<ActivityLayoutRecordsPayload>
{
    public override ActivityLayoutRecordsPayload Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new JsonException("Activity layout must be an array.");

        var records = document.RootElement.EnumerateArray()
            .Select(element => element.Deserialize<ActivityLayoutRecord>(options)
                ?? throw new JsonException("Activity layout records cannot be null."))
            .ToArray();
        return new(records);
    }

    public override void Write(Utf8JsonWriter writer, ActivityLayoutRecordsPayload value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var record in value.Records)
            JsonSerializer.Serialize(writer, record, options);
        writer.WriteEndArray();
    }
}

internal sealed record UpdateReusableActivityDraftPresentation(
    [property: JsonIgnore] string DraftId,
    long ExpectedRevision,
    string? PresentationLabel);

internal sealed record CreateReusableActivityDraftConflictCopy(
    [property: JsonIgnore] string DraftId,
    long ExpectedSourceRevision,
    ActivityContractView Contract,
    ActivityProviderManifest Provider,
    IReadOnlyList<ActivityLayoutRecord> Layout,
    string? PresentationLabel = null)
{
    public ActivityNodePresentationPayload? ActivityPresentation { get; init; }
}

internal sealed record ReplaceReusableActivityDraft(
    [property: JsonIgnore] string DraftId,
    long ExpectedRevision,
    ActivityContractView Contract,
    ActivityProviderManifest Provider,
    IReadOnlyList<ActivityLayoutRecord> Layout,
    string? PresentationLabel = null)
{
    public ActivityNodePresentationPayload? ActivityPresentation { get; init; }
}

internal sealed record DiscardReusableActivityDraft([property: JsonIgnore] string DraftId, long ExpectedRevision);

internal sealed record ValidateReusableActivityDraft([property: JsonIgnore] string DraftId, long ExpectedRevision);

internal sealed record MigrateReusableActivityDraft(
    [property: JsonIgnore] string DraftId,
    long ExpectedRevision,
    string TargetProviderKey,
    string TargetSchemaVersion);

internal sealed record ProposeReusableActivityContract(
    [property: JsonIgnore] string DraftId,
    long ExpectedRevision,
    string ExpectedProviderKey,
    string ExpectedProviderSchemaVersion,
    string ExpectedManifestFingerprint);

internal sealed record ApplyReusableActivityContractProposal(
    [property: JsonIgnore] string DraftId,
    long ExpectedRevision,
    string ExpectedProviderKey,
    string ExpectedProviderSchemaVersion,
    string ExpectedManifestFingerprint,
    string ProposalFingerprint,
    IReadOnlyList<string> SelectedChangeIds);

internal sealed record ListReusableActivityDefinitions(
    int Limit = 25,
    string? Cursor = null,
    string? Search = null,
    string? Authority = null,
    string? ProviderKey = null,
    string Sort = "identity-asc",
    bool ArchivedOnly = false);

internal sealed record GetReusableActivityDefinition(string DefinitionId);

internal sealed record ListReusableActivityDrafts(
    string DefinitionId,
    int Limit = 25,
    string? Cursor = null,
    string? Search = null,
    string? ProviderKey = null,
    string? Status = null,
    string Sort = "identity-asc");

internal sealed record GetReusableActivityDraft(string DraftId);

internal sealed record ListReusableActivityVersions(
    string DefinitionId,
    int Limit = 25,
    string? Cursor = null,
    string? Search = null,
    string? ProviderKey = null,
    string? Lifecycle = null,
    string Sort = "identity-asc");

internal sealed record GetReusableActivityVersion(string VersionId);

/// <summary>Validates the complete unsaved proposal without writing the draft or a persisted validation receipt.</summary>
internal sealed record ValidateReusableActivityCandidate(
    [property: JsonIgnore] string DraftId,
    long ExpectedRevision,
    ActivityContractView Contract,
    ActivityProviderManifest Provider,
    IReadOnlyList<ActivityLayoutRecord> Layout)
{
    public ActivityNodePresentationPayload? ActivityPresentation { get; init; }
}

/// <summary>Validates an unsaved proposal against the exact published version without writing a draft.</summary>
internal sealed record ValidateReusableActivityVersionCandidate(
    [property: JsonIgnore] string VersionId,
    ActivityContractView Contract,
    ActivityProviderManifest Provider,
    IReadOnlyList<ActivityLayoutRecord> Layout)
{
    public ActivityNodePresentationPayload? ActivityPresentation { get; init; }
}
