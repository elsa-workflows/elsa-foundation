using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Services;

namespace Elsa.Activities.Design.Api.Models;

internal sealed record ActivityUpgradeVersionIdentityView(
    string DefinitionId,
    string VersionId,
    string Version,
    string TemplateHash);

internal sealed record ActivityUpgradeReplacementView(
    ActivityUpgradeVersionIdentityView From,
    ActivityUpgradeVersionIdentityView To);

internal sealed record ActivityUpgradePlanView(
    string PlanId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    ActivityUpgradePlanStatus Status,
    IReadOnlyList<ActivityUpgradeReplacementView> Replacements,
    IReadOnlyList<ActivityUpgradeExpectedSnapshot> ExpectedSnapshots,
    IReadOnlyList<ActivityUpgradeStep> Steps,
    IReadOnlyList<ActivityUpgradeStage> Stages,
    ActivityUpgradePlanBinding? Binding,
    IReadOnlyList<ActivityDiagnostic> Diagnostics,
    string? PredecessorPlanId,
    string? SuccessorPlanId);

internal sealed record ActivityUpgradeApplyResultView(
    string PlanId,
    ActivityUpgradePlanStatus Status,
    DateTimeOffset AppliedAt,
    IReadOnlyList<ActivityUpgradeAppliedDraft> Drafts,
    IReadOnlyList<ActivityDiagnostic> Diagnostics,
    string? ReceiptId,
    string? StageId,
    IReadOnlyList<ActivityUpgradePublicationHandoff> AwaitingPublications);

internal sealed record ActivityUpgradeApplyReceiptView(
    string ReceiptId,
    string PlanId,
    string StageId,
    ActivityUpgradeApplyReceiptStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    ActivityUpgradeApplyResultView? Result,
    IReadOnlyList<ActivityDiagnostic> Diagnostics,
    int? RejectionStatusCode,
    string? RejectionCode);
