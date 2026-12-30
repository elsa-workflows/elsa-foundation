using System.Text.Json.Serialization;

namespace Elsa3.Migration.Tooling.Report;

// The report.json model, schema version 1 (spec 1237 FR-018 to FR-022, report.schema.json). It is serialized
// with the JSON baseline (ADR 0091); optional members are left out rather than written as null.

internal sealed record MigrationReport(
    int SchemaVersion,
    ReportTool Tool,
    string Command,
    int ExitCode,
    bool Redacted,
    ReportOptions Options,
    ReportSummary Summary,
    IReadOnlyList<ReportComponent> Components,
    IReadOnlyList<ReportDefinition> Definitions,
    IReadOnlyList<ReportVersionReference> NotConverted,
    IReadOnlyList<ReportMissingTarget> MissingTargets,
    IReadOnlyList<ReportFinding> RunFindings,
    IReadOnlyList<ReportInputFinding> InputFindings,
    ReportRun Run,
    ReportSuspectedSecrets SuspectedSecrets)
{
    public const int CurrentSchemaVersion = 1;

    public const string ToolName = "elsa3-migration-cli";

    /// <summary>
    /// The steps that start a workflow an expression chooses (spec 1255 FR-020). Left out when there are none. They
    /// belong with <see cref="MissingTargets"/>: the export cannot show which workflow such a step starts.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ReportComputedTarget>? ComputedTargets { get; init; }
}

internal sealed record ReportTool(string Name, string Version);

/// <param name="AllVersions"><c>--all-versions</c>.</param>
/// <param name="SourceTimeZone"><c>--source-time-zone</c>, the IANA zone the converter read Elsa 3 local dates in; absent when not given.</param>
/// <param name="SourceHttpTimeout"><c>--source-http-timeout</c>, the time-out converted HTTP requests keep; absent when not given.</param>
/// <param name="AlsoAsWorkflow"><c>--also-as-workflow</c>, the reusable workflows that migrate to a workflow too; absent when not given.</param>
internal sealed record ReportOptions(
    bool AllVersions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceTimeZone = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TimeSpan? SourceHttpTimeout = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? AlsoAsWorkflow = null);

internal sealed record ReportSummary(
    int Definitions,
    int GoesSmoothly,
    int Published,
    int Exported,
    int BlockedByDependency,
    int NotConverted,
    ReportCategoryCounts ByCategory,
    ReportBucketCounts ByBucket);

/// <param name="MustFixNotBlocked">
/// The <paramref name="MustFix"/> findings that need an edit: those left when the findings that only say "a definition
/// this one depends on was not published" are taken out.
/// </param>
internal sealed record ReportCategoryCounts(int MustFix, int Reconsider, int TakeIntoAccount, int MustFixNotBlocked);

internal sealed record ReportBucketCounts(int ConvertAsIs, int ConvertWithAdjustments, int Incompatible);

internal sealed record ReportComponent(string Kind, string Name, IReadOnlyList<string> Definitions, int Usages);

internal sealed record ReportDefinition(
    string DefinitionId,
    string? Name,
    int Version,
    string SourceVersionId,
    bool IsReusable,
    string Bucket,
    IReadOnlyList<string> BlockedBy,
    IReadOnlyList<string> DirectlyBlockedBy,
    bool Published,
    string? ExportedTo,
    IReadOnlyList<ReportFinding> Findings);

internal sealed record ReportVersionReference(string DefinitionId, int Version, string SourceVersionId);

internal sealed record ReportMissingTarget(string DefinitionId, IReadOnlyList<string> ReferencedBy);

/// <summary>A step of <paramref name="DefinitionId"/> that starts a workflow chosen at run time. No expression text.</summary>
internal sealed record ReportComputedTarget(string DefinitionId, string NodeId)
{
    public string Note => "starts a workflow chosen at run time; the export cannot show which";
}

/// <summary>
/// Where the export appears to hold secrets, in every version it has, converted or not. It never holds a value, a part of
/// one or a hash. It is no finding of the migration, so it does not change a definition's bucket or the exit code.
/// </summary>
internal sealed record ReportSuspectedSecrets(IReadOnlyList<ReportSuspectedSecret> Findings)
{
    public string Note =>
        "Fields that appear to hold a secret, found by name and by format. A finding can be a false alarm, and no findings does not prove that the export holds no secret: review scripts, URLs and request bodies by hand too. A file under inputFindings that is not valid JSON or holds no workflow definition was not searched. The migrated folder is not redacted.";
}

/// <param name="ActivityType">Left out, with <paramref name="NodeId"/>, for a field of the definition itself.</param>
/// <param name="Field">The activity input, the variable or the definition member that holds it.</param>
/// <param name="Path">The place of <paramref name="Field"/>; it stops there, because names inside the field are authored content.</param>
/// <param name="Kind">One of <see cref="Elsa.Workflows.Design.Validations.Core.SuspectedSecrets.SuspectedSecretKinds"/>.</param>
internal sealed record ReportSuspectedSecret(
    string DefinitionId,
    string? Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Version,
    string SourceVersionId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActivityType,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NodeId,
    string Field,
    string Path,
    string Kind);

internal sealed record ReportInputFinding(string File, ReportFinding Finding);

internal sealed record ReportRun(IReadOnlyList<string> Features, IReadOnlyList<string> SettingKeys, bool PersistenceOverridden);

internal sealed record ReportFinding(
    string Code,
    string Severity,
    string Category,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Remedy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ComponentKind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ComponentName,
    string Stage,
    string? Path,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NodeId,
    string Message,
    string Guidance,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? PublishStoppedHere,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Routine);
