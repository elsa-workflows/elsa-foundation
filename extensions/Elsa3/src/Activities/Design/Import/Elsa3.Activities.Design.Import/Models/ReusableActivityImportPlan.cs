using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa3.Models;
using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace Elsa3.Activities.Design.Import.Models;

public sealed class ReusableActivityImportCollection
{
    /// <param name="alsoAsWorkflow">
    /// The Elsa 3 definition ids of the reusable workflows a caller also starts by that id. Each one imports as its activity
    /// and as a workflow of the same id that runs the activity (#6850).
    /// </param>
    public ReusableActivityImportCollection(
        string collectionId,
        IReadOnlyList<Elsa3WorkflowDefinition> definitions,
        IReadOnlyList<string>? alsoAsWorkflow = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collectionId);
        ArgumentNullException.ThrowIfNull(definitions);

        CollectionId = collectionId;
        Definitions = definitions.ToArray();
        if (Definitions.Any(x => x is null))
            throw new ArgumentException("Elsa 3 reusable import collections cannot contain null definitions.", nameof(definitions));
        AlsoAsWorkflow = (alsoAsWorkflow ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    public string CollectionId { get; }
    public IReadOnlyList<Elsa3WorkflowDefinition> Definitions { get; }
    public IReadOnlyList<string> AlsoAsWorkflow { get; }
}

public sealed record ReusableActivityImportPlan(
    string PlanId,
    string CollectionId,
    IReadOnlyList<ReusableActivityImportItem> Items,
    IReadOnlyList<Elsa3MigrationDiagnostic> Diagnostics)
{
    public bool CanApply => Diagnostics.All(x => !x.IsError);

    /// <summary>
    /// What is wrong with <see cref="ReusableActivityImportCollection.AlsoAsWorkflow"/> itself. It belongs to no item, so it
    /// blocks an apply of any selection.
    /// </summary>
    public IEnumerable<Elsa3MigrationDiagnostic> AlsoAsWorkflowDiagnostics =>
        Diagnostics.Where(x => x.Code == ReusableActivityImportDiagnosticCodes.AlsoAsWorkflowUnknown);
}

/// <param name="WorkflowDefinitionId">The Elsa 4 workflow definition id; <c>null</c> for a reusable, unless it also imports as a workflow (<see cref="ReusableActivityImportCollection.AlsoAsWorkflow"/>).</param>
/// <param name="WorkflowVersionId">The Elsa 4 workflow version id; <c>null</c> when <paramref name="WorkflowDefinitionId"/> is.</param>
public sealed record ReusableActivityImportItem(
    string SourceDefinitionId,
    string SourceVersionId,
    int SourceVersion,
    string SourceFingerprint,
    bool IsReusable,
    string? WorkflowDefinitionId,
    string? WorkflowVersionId,
    string? ActivityDefinitionId,
    string? ActivityDefinitionVersionId,
    string? ActivityTypeKey,
    IReadOnlyList<ReusableActivityDependency> Dependencies,
    IReadOnlyList<ReusableActivityReferenceRewrite> Rewrites,
    IReadOnlyList<ReusableActivityDirectStart> DirectStarts,
    IReadOnlyList<Elsa3MigrationDiagnostic> Diagnostics,
    int ConverterRevision = 0)
{
    public string? SourceName { get; init; }
    public bool CanApply => Diagnostics.All(x => !x.IsError);
}

public sealed record ReusableActivityDependency(
    string OwnerSourceVersionId,
    string TargetSourceDefinitionId,
    string TargetSourceVersionId,
    string TargetActivityDefinitionVersionId,
    string NodeId);

public sealed record ReusableActivityReferenceRewrite(
    string OwnerSourceVersionId,
    string NodeId,
    string TargetSourceVersionId,
    string TargetActivityDefinitionVersionId);

public sealed record ReusableActivityDirectStart(string NodeId, string ActivityType);

/// <param name="TenantId">
/// Without an <paramref name="AccessScope"/>: the tenant stamped on the imported rows, as an access scope's tenant is.
/// The import at engine start passes its persistence scope's tenant, so the publishers authorize the same tenant the
/// commit writes (spec 235).
/// </param>
/// <param name="OperationKey">
/// Without an <paramref name="AccessScope"/>: the publish phase's operation key instead of the plan id. A caller that
/// applies the same input again passes a new key, so a publication refused earlier is attempted again (spec 235).
/// </param>
public sealed record ReusableActivityImportApplyRequest(
    string PlanId,
    ReusableActivityImportCollection Collection,
    IReadOnlyCollection<string> SelectedSourceVersionIds,
    ReusableActivityImportAccessScope? AccessScope = null,
    string? IdempotencyKey = null,
    string? TenantId = null,
    string? OperationKey = null)
{
    public bool? PublishImportedActivities { get; init; }
}

/// <param name="Warnings">Conversion warnings of the applied items (runtime differences); the receipt stores them too.</param>
/// <param name="Publications">The publish phase's states of the reusable versions, also when there is no receipt.</param>
/// <param name="Workflows">One entry per workflow version the mutation holds.</param>
public sealed record ReusableActivityImportApplyResult(
    string PlanId,
    IReadOnlyList<string> AppliedSourceVersionIds,
    bool NoOp,
    ReusableActivityImportReceipt? Receipt = null,
    IReadOnlyList<Elsa3MigrationDiagnostic>? Warnings = null,
    IReadOnlyList<ReusableActivityPublicationState>? Publications = null,
    IReadOnlyList<ReusableActivityImportedWorkflowVersion>? Workflows = null);

/// <summary>A workflow version an apply wrote or found already written.</summary>
/// <param name="SourceVersionId">The Elsa 3 version id it was converted from.</param>
/// <param name="Version">Its SemVer, <c>{n}.0.0</c> for Elsa 3 version n.</param>
public sealed record ReusableActivityImportedWorkflowVersion(
    string SourceVersionId,
    string WorkflowDefinitionId,
    string WorkflowVersionId,
    string Version);

/// <summary>
/// Complete Design mutation handed to the atomic adapter. <see cref="Activities"/> are in publish order: dependencies
/// first, then ascending version within one definition.
/// </summary>
public sealed record ReusableActivityImportMutation(
    string PlanId,
    string CollectionId,
    IReadOnlyList<string> SourceVersionIds,
    IReadOnlyList<ImportedReusableActivity> Activities,
    IReadOnlyList<ImportedWorkflow> Workflows,
    ReusableActivityImportAccessScope? AccessScope = null,
    string? IdempotencyKey = null,
    IReadOnlyList<Elsa3MigrationDiagnostic>? Warnings = null)
{
    public bool? PublishImportedActivities { get; init; }
}

/// <summary>
/// One reusable Elsa 3 workflow version mapped to a graph activity. <paramref name="Body"/> is the mapped workflow state
/// the version's graph manifest carries, kept so the import can admit it before the commit. The commit writes the
/// definition and its authoring state; the version itself is published afterwards through a draft (spec 246 D-1).
/// </summary>
/// <param name="SourceDefinitionId">The Elsa 3 definition id the activity's provenance binding names.</param>
public sealed record ImportedReusableActivity(
    string SourceDefinitionId,
    ActivityDefinition Definition,
    ImportedReusableActivityVersion Version,
    ActivityDefinitionAuthoringState AuthoringState,
    WorkflowDefinitionState Body);

/// <summary>
/// What the publish phase publishes for one imported reusable version: the plan's deterministic id, which callers
/// already reference, its SemVer and the draft content.
/// </summary>
/// <param name="Version">The SemVer, <c>{n}.{R}.0</c> for Elsa 3 version n at converter revision R (<see cref="ReusableActivityImportIdentity.ImportedVersion"/>).</param>
/// <param name="GraphManifest">The schema-2 graph manifest the draft carries as its provider payload.</param>
/// <param name="DependsOn">The ids of the imported versions this one uses; each is published before it.</param>
/// <param name="ConverterRevision">The converter revision this version was converted at (#3921); 0 for an import before revisions existed.</param>
public sealed record ImportedReusableActivityVersion(
    string Id,
    string DefinitionId,
    string Version,
    string SourceVersionId,
    ActivityContract Contract,
    JsonElement GraphManifest,
    IReadOnlyList<string> DependsOn,
    DateTimeOffset CreatedAt,
    int ConverterRevision = 0)
{
    /// <summary>The import's tenant, stamped by the importer before the commit.</summary>
    public string? TenantId { get; set; }

    /// <summary>Source-authored positions for retained graph nodes; separate from the published graph manifest.</summary>
    public IReadOnlyList<Elsa3ConvertedNodePosition> Layout { get; init; } = [];

    /// <summary>The draft the publish phase publishes this version from; deterministic, so a resumed apply finds it.</summary>
    public string DraftId => ReusableActivityImportIdentity.ActivityDraft(SourceVersionId, ConverterRevision);
}

public sealed record ImportedWorkflow(
    string SourceDefinitionId,
    string SourceVersionId,
    WorkflowDefinition Definition,
    WorkflowDefinitionVersion Version)
{
    public IReadOnlyList<DesignMetadataRecord> Layout { get; init; } = [];
}

public sealed record ReusableActivityImportCommitResult(
    bool NoOp,
    ReusableActivityImportReceipt? Receipt = null);

public sealed record ReusableActivityImportAccessScope(string? TenantId, string UserId)
{
    public string TenantScope => TenantId is null ? "global:" : $"tenant:{TenantId}";
}

public sealed record ReusableActivityImportCollectionHandle(
    string Handle,
    ReusableActivityImportAccessScope AccessScope,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    long ContentLength,
    ReusableActivityImportCollection Collection);

public sealed record ReusableActivityImportUploadResult(
    string CollectionHandle,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    int SourceVersionCount,
    long ContentLength);

public sealed record ReusableActivityImportAnalysisPage(
    string CollectionHandle,
    string PlanId,
    int Offset,
    int Limit,
    int Processed,
    int Total,
    int ProcessedDiagnostics,
    int TotalDiagnostics,
    bool IsComplete,
    int? NextOffset,
    IReadOnlyList<ReusableActivityImportItem> Items,
    IReadOnlyList<Elsa3MigrationDiagnostic> Diagnostics);

public sealed record ReusableActivityImportSelectionReadiness(
    string CollectionHandle,
    string PlanId,
    IReadOnlyList<string> RequestedSourceVersionIds,
    IReadOnlyList<string> ExpandedSourceVersionIds,
    IReadOnlyList<string> AddedDependencySourceVersionIds,
    bool IsReady,
    IReadOnlyList<Elsa3MigrationDiagnostic> Diagnostics);

public enum ReusableActivityImportReceiptStatus
{
    Applied,
    AlreadyImported
}

public sealed record ReusableActivityImportReceipt(
    string ReceiptId,
    string CollectionHandle,
    string PlanId,
    string IdempotencyKey,
    string SelectionFingerprint,
    ReusableActivityImportAccessScope AccessScope,
    ReusableActivityImportReceiptStatus Status,
    DateTimeOffset CompletedAt,
    IReadOnlyList<ReusableActivityImportSourceReceipt> Sources)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? PublishImportedActivities { get; init; }

    /// <summary>
    /// The conversion warnings of the apply that produced this receipt (runtime differences, spec 236 R-7). Stored with
    /// the receipt, so a replay and a status read return the same warnings (spec 246 D-3).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Elsa3MigrationDiagnostic>? Warnings { get; init; }

    /// <summary>
    /// The publication state of each selected reusable version, in publish order (spec 246 R-6). Filled by the apply, a
    /// replay and a status read from the publication store; never persisted.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ReusableActivityPublicationState>? Publications { get; init; }
}

/// <summary>What the commit made or reused for one selected Elsa 3 source version.</summary>
/// <remarks>
/// <para>
/// A reusable source version imports as its activity, so its workflow members are <c>null</c> unless it also imports as a
/// workflow; any other source version has a workflow and no activity.
/// </para>
/// <para>
/// <c>ActivityVersionDisposition</c> describes the commit, not publication: <c>Created</c> means the version was not yet
/// published when the commit ran, so the publish phase was to publish it. Whether it is published now, and why not, is
/// the receipt's <c>Publications</c> (spec 246 R-6).
/// </para>
/// </remarks>
public sealed record ReusableActivityImportSourceReceipt(
    string SourceDefinitionId,
    string SourceVersionId,
    string? WorkflowDefinitionId,
    string? WorkflowVersionId,
    ReusableActivityImportResourceDisposition? WorkflowDisposition,
    string? WorkflowNavigationIdentity,
    string? ActivityDefinitionId,
    string? ActivityDefinitionVersionId,
    ReusableActivityImportResourceDisposition? ActivityDefinitionDisposition,
    ReusableActivityImportResourceDisposition? ActivityVersionDisposition,
    string? ActivityDefinitionNavigationIdentity,
    string? ActivityVersionNavigationIdentity)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ActivityDraftId { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkflowDraftSourceVersionId { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }
}

public enum ReusableActivityImportResourceDisposition
{
    Created,
    Reused
}

public sealed class ReusableActivityImportValidationException(
    string message,
    IReadOnlyList<Elsa3MigrationDiagnostic> diagnostics)
    : InvalidOperationException(message)
{
    public IReadOnlyList<Elsa3MigrationDiagnostic> Diagnostics { get; } = diagnostics;
}

public sealed class ReusableActivityImportNotFoundException(string message) : InvalidOperationException(message);

public sealed class ReusableActivityImportExpiredException(string handle)
    : InvalidOperationException($"Elsa 3 import collection '{handle}' has expired.")
{
    public string Handle { get; } = handle;
}

public sealed class ReusableActivityImportIdempotencyConflictException(string idempotencyKey)
    : InvalidOperationException($"Elsa 3 import idempotency key '{idempotencyKey}' is already bound to a different request.")
{
    public string IdempotencyKey { get; } = idempotencyKey;
}

public sealed class ReusableActivityDraftImportUnavailableException(string message) : NotSupportedException(message);

public class ReusableActivityImportCollisionException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);

public sealed class ReusableActivityWorkflowDraftConflictException(
    string workflowDefinitionId,
    string workflowDraftId,
    string message)
    : ReusableActivityImportCollisionException(message)
{
    public string WorkflowDefinitionId { get; } = workflowDefinitionId;
    public string WorkflowDraftId { get; } = workflowDraftId;
}

public sealed class ReusableActivityImportPersistenceException(string operation, string identity, Exception innerException)
    : InvalidOperationException($"Elsa 3 import persistence operation '{operation}' failed for '{identity}'.", innerException)
{
    public string Operation { get; } = operation;
    public string Identity { get; } = identity;
}

public sealed class ReusableActivityImportPayloadException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);

public static class ReusableActivityImportDiagnosticCodes
{
    public const string DuplicateSourceVersion = "ELS3-REUSABLE-DUPLICATE-SOURCE-VERSION";
    public const string DuplicateNodeId = "ELS3-REUSABLE-DUPLICATE-NODE-ID";
    public const string InvalidSource = "ELS3-REUSABLE-INVALID-SOURCE";
    public const string MissingReference = "ELS3-REUSABLE-MISSING-REFERENCE";
    public const string AmbiguousReference = "ELS3-REUSABLE-AMBIGUOUS-REFERENCE";
    public const string UnsupportedReference = "ELS3-REUSABLE-UNSUPPORTED-REFERENCE";
    public const string UnsupportedTrigger = "ELS3-REUSABLE-UNSUPPORTED-TRIGGER";
    public const string DependencyCycle = "ELS3-REUSABLE-DEPENDENCY-CYCLE";
    public const string PlanChanged = "ELS3-REUSABLE-PLAN-CHANGED";
    public const string SelectionNotClosed = "ELS3-REUSABLE-SELECTION-NOT-CLOSED";
    public const string SelectionInvalid = "ELS3-REUSABLE-SELECTION-INVALID";
    public const string CollectionExpired = "ELS3-REUSABLE-COLLECTION-EXPIRED";
    public const string IdempotencyConflict = "ELS3-REUSABLE-IDEMPOTENCY-CONFLICT";
    public const string IdentityCollision = "ELS3-REUSABLE-IDENTITY-COLLISION";

    /// <summary>
    /// A reusable workflow starts from a leaf trigger. Elsa 4 cannot start a reusable activity from a trigger, so the
    /// import refuses it rather than leave the trigger in the graph body (spec 246 D-6).
    /// </summary>
    public const string UnsupportedStartTrigger = "ELS3-REUSABLE-UNSUPPORTED-START-TRIGGER";

    /// <summary>
    /// The selection holds a reusable workflow but the host cannot publish imported activities: no
    /// <c>IReusableActivityImportPublisher</c> is registered (spec 246 R-1).
    /// </summary>
    public const string PublishingUnavailable = "ELS3-REUSABLE-PUBLISHING-UNAVAILABLE";

    /// <summary>
    /// An imported reusable version was not published because a version it uses was not published; publishing that one
    /// first publishes this one on the next apply (spec 246 R-5).
    /// </summary>
    public const string DependencyNotPublished = "ELS3-REUSABLE-DEPENDENCY-NOT-PUBLISHED";

    /// <summary>
    /// A Dispatch Workflow, Execute Workflow or Bulk Dispatch Workflows starts, by literal id, a workflow whose newest
    /// version in the collection is usable as an activity. Without
    /// <see cref="ReusableActivityImportCollection.AlsoAsWorkflow"/> it imports as an activity only, so Elsa 4 has no
    /// workflow of it to start.
    /// </summary>
    public const string DispatchTargetIsActivity = "ELS3-REUSABLE-DISPATCH-TARGET-IS-ACTIVITY";

    /// <summary>
    /// <see cref="ReusableActivityImportCollection.AlsoAsWorkflow"/> names a definition the collection holds no reusable
    /// version of (#6850).
    /// </summary>
    public const string AlsoAsWorkflowUnknown = "ELS3-REUSABLE-ALSO-AS-WORKFLOW-UNKNOWN";

    /// <summary>
    /// Info: a reusable version names another activity category than the definition's oldest version. Elsa 4 keeps one
    /// category per imported activity, the oldest version's like its display name, so a later export imports onto the
    /// same activity definition (#6068).
    /// </summary>
    public const string CategoryFromOldestVersion = "ELS3-REUSABLE-CATEGORY-FROM-OLDEST-VERSION";
}

public static class ReusableActivityImportIdentity
{
    public static string Create(string kind, params string[] fields)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        var writer = new ArrayBufferWriter<byte>();
        Span<byte> length = stackalloc byte[4];
        foreach (var field in fields.Prepend(kind))
        {
            var bytes = Encoding.UTF8.GetBytes(field ?? string.Empty);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
            writer.Write(length);
            writer.Write(bytes);
        }
        return $"elsa3-{kind}-{Convert.ToHexStringLower(SHA256.HashData(writer.WrittenSpan))}";
    }

    public static string ActivityTypeKey(string sourceDefinitionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDefinitionId);
        return $"elsa3.workflow.{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sourceDefinitionId)))}";
    }

    /// <summary>The receipt identity of one idempotency key within the exact tenant-plus-user operation scope.</summary>
    public static string Receipt(string idempotencyKey, ReusableActivityImportAccessScope accessScope)
    {
        ArgumentNullException.ThrowIfNull(accessScope);
        return Create("receipt", accessScope.TenantScope, accessScope.UserId, idempotencyKey);
    }

    /// <summary>The tenant-owned provenance binding identity of one imported Design definition.</summary>
    public static string DefinitionBinding(string targetDocumentKind, string targetDefinitionId) =>
        Create("definition-binding", targetDocumentKind, targetDefinitionId);

    /// <summary>
    /// The SemVer of Elsa 3 version <paramref name="sourceVersion"/> imported at <paramref name="converterRevision"/>:
    /// <c>{n}.{R}.0</c> (spec 235 R-8, #3921). The major is the Elsa 3 number, the minor the converter revision, so a
    /// converter upgrade re-imports the same Elsa 3 version as a newer Elsa 4 version beside the earlier one, never over it.
    /// </summary>
    public static string ImportedVersion(int sourceVersion, int converterRevision)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(converterRevision);
        return string.Create(CultureInfo.InvariantCulture, $"{sourceVersion}.{converterRevision}.0");
    }

    /// <summary>
    /// The Elsa 4 workflow version id of Elsa 3 source version <paramref name="sourceVersionId"/> imported at
    /// <paramref name="converterRevision"/>. Revision 0 keeps the Elsa 3 id itself, as every import before revisions
    /// existed did, so stored data stays valid; a later revision derives a new deterministic id, so the re-import is a new
    /// version and never collides with what an earlier converter wrote.
    /// </summary>
    public static string WorkflowVersion(string sourceVersionId, int converterRevision) =>
        Revised("workflow-version", sourceVersionId, converterRevision) ?? sourceVersionId;

    /// <summary>
    /// The id of one imported reusable activity version, the same on every host that imports or loads it, so callers can
    /// name the version before it is published.
    /// </summary>
    public static string ActivityVersion(string sourceDefinitionId, int sourceVersion, int converterRevision) =>
        ActivityCatalogStableIds.VersionId(ActivityTypeKey(sourceDefinitionId), ImportedVersion(sourceVersion, converterRevision))!;

    /// <summary>The draft an imported reusable activity version is published from, at one converter revision.</summary>
    public static string ActivityDraft(string sourceVersionId, int converterRevision) =>
        Revised("activity-draft", sourceVersionId, converterRevision) ?? Create("activity-draft", sourceVersionId);

    /// <summary>The layout of that draft.</summary>
    public static string ActivityDraftLayout(string sourceVersionId, int converterRevision) =>
        Revised("activity-draft-layout", sourceVersionId, converterRevision) ?? Create("activity-draft-layout", sourceVersionId);

    private static string? Revised(string kind, string sourceVersionId, int converterRevision)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(converterRevision);
        return converterRevision == 0 ? null : Create(kind, sourceVersionId, converterRevision.ToString(CultureInfo.InvariantCulture));
    }
}
