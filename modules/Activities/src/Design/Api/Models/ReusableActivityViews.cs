using Elsa.Activities.Design.Core.Models;
using Elsa.Primitives.Models;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Activities.Design.Api.Models;

public sealed record ActivityTypeReferenceView(string Alias, string CollectionKind)
{
    /// <summary>The pinned C# type nullability on a read-only CLR contract. An authored contract leaves it unset: its members accept null whatever their type.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SupportsNull { get; init; }
}

internal sealed record ActivityInputDefaultView(string Syntax, JsonElement Value);

internal sealed record ActivityInputContractView(
    string ReferenceKey,
    string Name,
    ActivityTypeReferenceView Type,
    bool IsRequired,
    [property: JsonIgnore] bool IsNullable,
    ActivityInputDefaultView? Default,
    string StorageDriverKey,
    ActivityBoundaryDurability Durability = ActivityBoundaryDurability.Required,
    string? DisplayName = null,
    string? Description = null,
    string? Category = null,
    float Order = 0,
    string? UiHint = null,
    JsonElement? UiSpecifications = null);

internal sealed record ActivityOutputContractView(
    string ReferenceKey,
    string Name,
    ActivityTypeReferenceView Type,
    bool IsRequired,
    [property: JsonIgnore] bool IsNullable,
    string StorageDriverKey,
    ActivityBoundaryDurability Durability = ActivityBoundaryDurability.Required,
    string? DisplayName = null,
    string? Description = null,
    string? Category = null,
    float Order = 0,
    string? UiHint = null,
    JsonElement? UiSpecifications = null,
    ValueRepresentation? SourceRepresentation = null);

internal sealed record ActivityOutcomeContractView(
    string ReferenceKey,
    string Name,
    bool IsEmitted,
    string? Description = null);

internal sealed record ActivityContractView(
    string ContractSchemaVersion,
    IReadOnlyList<ActivityInputContractView> Inputs,
    IReadOnlyList<ActivityOutputContractView> Outputs,
    IReadOnlyList<ActivityOutcomeContractView> Outcomes);

internal sealed record ActivityDefinitionIdentityView(
    string DefinitionId,
    string ActivityTypeKey,
    string? TenantId,
    string Category,
    string DisplayName,
    string? Description,
    ActivityContentAuthority ContentAuthority,
    ActivityDefinitionForkOrigin? ForkedFrom,
    string? HeadVersionId,
    string? RecommendedVersionId);

internal sealed record ActivityDefinitionRecommendationView(
    string DefinitionId,
    string? HeadVersionId,
    string? RecommendedVersionId,
    DateTimeOffset ChangedAt,
    string Reason);

internal sealed record RecommendedActivityDefinitionView(
    string DefinitionId,
    string ActivityTypeKey,
    string? TenantId,
    string Category,
    string DisplayName,
    string? Description,
    string VersionId,
    string Version,
    bool IsAvailable,
    string? UnavailableReason);

internal sealed record RecommendedActivityDefinitionPageView(
    IReadOnlyList<RecommendedActivityDefinitionView> Items,
    int? NextOffset);

internal sealed record ReusableActivityDefinitionMutationView(
    ActivityDefinitionIdentityView Definition,
    ReusableActivityDraftSummaryView Draft);

internal enum ActivityForkCandidateLifecycleView
{
    Reserved,
    Applied,
    Expired
}

internal enum ActivityForkOutcomeView
{
    Applied,
    AlreadyApplied,
    Stale,
    Expired,
    Rejected,
    Collision,
    Failed,
    OutcomeUnknown
}

internal sealed record ActivityForkAccessBindingView(string Fingerprint);

internal sealed record ActivityForkSourceView(
    string DefinitionId,
    string VersionId,
    string Version,
    ActivityDefinitionVersionLifecycle Lifecycle,
    string ProviderKey,
    string ProviderSchemaVersion,
    string ProviderFingerprint);

internal sealed record ActivityForkPresentationView(
    string Category,
    string DisplayName,
    string? Description);

internal sealed record ActivityForkTargetView(
    string DefinitionId,
    string ActivityTypeKey,
    string DraftId,
    string ProviderKey,
    string ProviderSchemaVersion,
    string ManifestFingerprint,
    ActivityContractView Contract);

internal sealed record ActivityForkProviderMigrationView(
    string SourceProviderKey,
    string SourceProviderSchemaVersion,
    string TargetProviderKey,
    string TargetProviderSchemaVersion,
    string TargetManifestFingerprint,
    IReadOnlyList<ActivityDiagnostic> Diagnostics);

internal sealed record ActivityForkContractChangeView(
    string Kind,
    string? ReferenceKey,
    string Detail);

internal sealed record ActivityForkContractComparisonView(
    string SourceFingerprint,
    string TargetFingerprint,
    bool IsCompatible,
    IReadOnlyList<ActivityForkContractChangeView> Changes);

internal sealed record ActivityForkPreviewView(
    string CandidateId,
    string RequestFingerprint,
    ActivityForkCandidateLifecycleView Status,
    ActivityForkAccessBindingView AccessBinding,
    ActivityForkSourceView Source,
    ActivityForkPresentationView Presentation,
    ActivityForkTargetView Target,
    ActivityForkProviderMigrationView ProviderMigration,
    ActivityForkContractComparisonView ContractComparison,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);

internal sealed record ActivityForkReceiptView(
    string IdempotencyKey,
    string CandidateId,
    string RequestFingerprint,
    ActivityForkOutcomeView Outcome,
    ActivityForkAccessBindingView AccessBinding,
    ActivityDefinitionIdentityView Definition,
    ReusableActivityDraftSummaryView Draft,
    DateTimeOffset AppliedAt);

internal sealed record ReusableActivityDraftSummaryView(
    string DraftId,
    string DefinitionId,
    long Revision,
    string? SourceVersionId,
    ActivityDefinitionDraftStatus Status,
    string ProviderKey,
    string ProviderSchemaVersion,
    DateTimeOffset UpdatedAt,
    string? PresentationLabel = null);

internal sealed record ActivityManagementSnapshotView(string SnapshotId, DateTimeOffset AsOf);

internal sealed record ActivityManagementPageView<T>(
    IReadOnlyList<T> Items,
    int Count,
    long TotalCount,
    bool HasMore,
    string? Continuation,
    ActivityManagementSnapshotView Snapshot);

internal sealed record ActivityDefinitionVersionReferenceView(
    string VersionId,
    string Version,
    ActivityDefinitionVersionLifecycle Lifecycle,
    string ProviderKey,
    string ProviderSchemaVersion);

internal sealed record ActivityDefinitionLifecycleSummaryView(
    long DraftCount,
    long VersionCount,
    ActivityDefinitionVersionReferenceView? Head,
    ActivityDefinitionVersionReferenceView? Recommendation);

internal sealed record ReusableActivityDefinitionManagementView(
    ActivityDefinitionIdentityView Definition,
    ActivityDefinitionLifecycleSummaryView Lifecycle,
    IReadOnlyList<ActivityActionAvailabilityView> Actions,
    DateTimeOffset UpdatedAt);

internal sealed record ActivityActionAvailabilityView(string Action, bool Allowed, string? UnavailableCode = null);

internal sealed record ReusableActivityDraftManagementView(
    ReusableActivityDraftSummaryView Draft,
    IReadOnlyList<ActivityActionAvailabilityView> Actions);

internal sealed record ReusableActivityVersionManagementView(
    ReusableActivityVersionSummaryView Version,
    string ProviderKey,
    string ProviderSchemaVersion,
    bool IsRecommended,
    IReadOnlyList<ActivityActionAvailabilityView> Actions);

internal sealed record ActivityProviderManifestView(
    string ProviderKey,
    string SchemaVersion,
    string ManifestFingerprint,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Payload);

internal sealed record ActivityProviderManifestSchemaCapabilityView(
    string SchemaVersion,
    bool IsAuthorable,
    IReadOnlyList<string> MigratableFromSchemaVersions)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ActivityProviderManifestSourceView>? MigratableFrom { get; init; }
}

internal sealed record ActivityProviderManifestSourceView(string ProviderKey, string SchemaVersion);

internal sealed record ActivityProviderAuthoringCapabilityView(
    string ProviderKey,
    string DisplayName,
    IReadOnlyList<ActivityProviderManifestSchemaCapabilityView> ManifestSchemas,
    IReadOnlyList<ActivityOutcomeContractView> RequiredOutcomes);

internal sealed record ActivityContractTypeCapabilityView(
    string Alias,
    string DisplayName,
    string Category,
    string DefaultEditor,
    IReadOnlyList<string> SupportedCollectionKinds,
    bool SupportsDurability,
    IReadOnlyList<string> CompatibleStorageDriverKeys);

internal sealed record ActivityAuthoringCapabilitiesView(
    IReadOnlyList<string> ContractSchemaVersions,
    ActivityTypeKeyRules ActivityTypeKeyRules,
    IReadOnlyList<ActivityProviderAuthoringCapabilityView> Providers,
    IReadOnlyList<ActivityContractTypeCapabilityView> Types,
    IReadOnlyList<string> StorageDriverKeys,
    string SnapshotFingerprint);

/// <summary>
/// The material hashed into <see cref="ActivityAuthoringCapabilitiesView.SnapshotFingerprint"/>.
/// The fingerprint is wire-visible, so this record's property names and order are a frozen
/// contract: serialized with camel-case Web defaults they must keep producing the exact bytes
/// the original anonymous-type snapshot emitted.
/// </summary>
internal sealed record ActivityAuthoringCapabilitiesSnapshot(
    IReadOnlyList<string> ContractSchemaVersions,
    ActivityTypeKeyRules ActivityTypeKeyRules,
    IReadOnlyList<ActivityProviderAuthoringCapabilityView> Providers,
    IReadOnlyList<ActivityContractTypeCapabilityView> Types,
    IReadOnlyList<string> StorageDriverKeys);

internal sealed record ActivityContractProposalChangeView(
    string ChangeId,
    ActivityContractProposalOperation Operation,
    ActivityContractMemberKind MemberKind,
    string ReferenceKey,
    ActivityInputContractView? Input,
    ActivityOutputContractView? Output,
    ActivityOutcomeContractView? Outcome);

internal sealed record ActivityContractProposalView(
    string DraftId,
    long Revision,
    string ProviderKey,
    string ProviderSchemaVersion,
    string ManifestFingerprint,
    string ProposalFingerprint,
    IReadOnlyList<ActivityContractProposalChangeView> Changes,
    IReadOnlyList<ActivityDiagnostic> Diagnostics);

/// <summary>
/// The exact payload hashed into <see cref="ActivityContractProposalView.ProposalFingerprint"/>.
/// Property names and order must keep producing the bytes of the original anonymous-type payload:
/// the fingerprint is wire-visible and clients replay it on apply.
/// </summary>
internal sealed record ActivityContractProposalFingerprintSnapshot(
    string DraftId,
    long Revision,
    string ProviderKey,
    string ProviderSchemaVersion,
    string ManifestFingerprint,
    IReadOnlyList<ActivityContractProposalChange> Changes,
    IReadOnlyList<ActivityDiagnostic> Diagnostics);

internal sealed record ActivityDraftValidationView(
    string DraftId,
    long Revision,
    bool IsValid,
    DateTimeOffset ValidatedAt,
    IReadOnlyList<ActivityDiagnostic> Diagnostics);

internal sealed record ReusableActivityDraftView(
    string DraftId,
    string DefinitionId,
    string? TenantId,
    long Revision,
    string? SourceVersionId,
    ActivityDefinitionDraftStatus Status,
    ActivityContractView Contract,
    ActivityProviderManifestView Provider,
    IReadOnlyList<ActivityLayoutRecord> Layout,
    ActivityDraftValidationView? Validation,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? PresentationLabel = null)
{
    public IReadOnlyList<ActivityNodePresentationRecord> ActivityPresentation { get; init; } = [];
}

internal sealed record ReusableActivityVersionSummaryView(
    string VersionId,
    string DefinitionId,
    string Version,
    ActivityDefinitionVersionLifecycle Lifecycle,
    DateTimeOffset PublishedAt);

internal sealed record ActivityPublishedTemplateView(
    string TemplateId,
    string TemplateHash,
    string SourceReferenceId,
    string ProviderFingerprint,
    long DirectDependencyCount,
    long ClosedTemplateCount,
    IReadOnlyList<ActivityRuntimeRequirementDeclaration> RuntimeRequirements);

internal sealed record ReusableActivityVersionView(
    ActivityDefinitionIdentityView Definition,
    string VersionId,
    string Version,
    string? SourceDraftId,
    string? SourceVersionId,
    ActivityContractView Contract,
    ActivityProviderManifestView Provider,
    ActivityPublishedTemplateView Template,
    ActivityDefinitionVersionLifecycle Lifecycle,
    DateTimeOffset PublishedAt)
{
    public IReadOnlyList<ActivityNodePresentationRecord> ActivityPresentation { get; init; } = [];
}

internal sealed record ReusableActivityVersionLifecycleView(
    string VersionId,
    ActivityDefinitionVersionLifecycle Lifecycle,
    string Reason,
    DateTimeOffset ChangedAt);
