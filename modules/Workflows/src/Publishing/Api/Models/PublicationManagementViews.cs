using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Publishing.Api.Models;

internal sealed record PublicationView(
    string PublicationId,
    string DefinitionId,
    string VersionId,
    string ArtifactId,
    string SlotName,
    string? SourceReferenceId,
    PublicationStatusView Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset? RetiredAt,
    PublicationFailure? Failure)
{
    public static PublicationView From(PublicationRecord publication) =>
        new(
            publication.PublicationId,
            publication.WorkflowDefinitionId,
            publication.WorkflowDefinitionVersionId,
            publication.ArtifactId,
            publication.SlotName,
            publication.SourceReferenceId,
            PublicationContract.ToView(publication.Status),
            publication.CreatedAt,
            publication.ActivatedAt,
            publication.RetiredAt,
            publication.Failure);
}

internal sealed record PublicationSlotView(
    string SlotId,
    string DefinitionId,
    string SlotName,
    string? ActivePublicationId,
    long Revision,
    DateTimeOffset UpdatedAt,
    PublicationStatusView? Status,
    PublicationView? Publication)
{
    public static PublicationSlotView From(WorkflowActivationSlot slot, PublicationRecord? publication) =>
        new(
            slot.SlotId,
            slot.WorkflowDefinitionId,
            slot.SlotName,
            slot.ActiveActivationId,
            slot.Revision,
            slot.UpdatedAt,
            publication is null ? null : PublicationContract.ToView(publication.Status),
            publication is null ? null : PublicationView.From(publication));
}

internal sealed record PublicationPolicyView(
    string DefinitionId,
    PublicationPolicyDefaultActionView DefaultAction,
    string DefaultSlotName,
    PublicationPolicySourceView Source,
    long Revision,
    DateTimeOffset UpdatedAt)
{
    public static PublicationPolicyView From(string workflowDefinitionId, PublicationPolicy policy, PublicationPolicySource source) =>
        new(workflowDefinitionId, PublicationPolicyContract.ToView(policy.DefaultAction), policy.DefaultSlotName, PublicationContract.ToView(source), policy.Revision, policy.UpdatedAt);
}

internal enum PublicationPolicyDefaultActionView
{
    Replace,
    RequireExplicitSlot
}

internal static class PublicationPolicyContract
{
    public static PublicationPolicyDefaultActionView ToView(PublicationPolicyDefaultAction action) => action switch
    {
        PublicationPolicyDefaultAction.ReplaceDefaultSlot => PublicationPolicyDefaultActionView.Replace,
        PublicationPolicyDefaultAction.RequireExplicitSlot => PublicationPolicyDefaultActionView.RequireExplicitSlot,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unsupported publication policy action.")
    };

    public static PublicationPolicyDefaultAction ToModel(PublicationPolicyDefaultActionView action) => action switch
    {
        PublicationPolicyDefaultActionView.Replace => PublicationPolicyDefaultAction.ReplaceDefaultSlot,
        PublicationPolicyDefaultActionView.RequireExplicitSlot => PublicationPolicyDefaultAction.RequireExplicitSlot,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unsupported publication policy action.")
    };
}

internal enum PublicationActionView
{
    Replace,
    SideBySide
}

internal enum PublicationPolicySourceView
{
    Request,
    Workflow,
    Host
}

internal enum PublicationTriggerChangeKindView
{
    Added,
    Removed,
    Retained
}

internal enum PublicationTriggerCardinalityView
{
    Exclusive,
    FanOut
}

internal sealed record PublicationTriggerChangeView(
    PublicationTriggerChangeKindView Change,
    string Key,
    PublicationTriggerCardinalityView Cardinality)
{
    public static PublicationTriggerChangeView From(PublicationTriggerChange change)
    {
        var claim = change.CandidateClaim ?? change.ExistingClaim
            ?? throw new InvalidOperationException("A publication trigger change must identify a candidate or existing claim.");
        return new(
            PublicationContract.ToView(change.Change),
            PublicationContract.TriggerKey(change.StimulusType, change.StimulusHash),
            PublicationContract.ToView(claim.Cardinality));
    }
}

internal sealed record PublicationTriggerConflictView(
    string Key,
    PublicationTriggerCardinalityView Cardinality,
    string PublicationId,
    string SlotName)
{
    public string? Descriptor { get; init; }

    public static PublicationTriggerConflictView From(PublicationTriggerConflict conflict) =>
        new(
            PublicationContract.TriggerKey(conflict.StimulusType, conflict.StimulusHash),
            PublicationContract.ToView(conflict.Cardinality),
            conflict.PublicationId,
            conflict.SlotName)
        {
            Descriptor = conflict.Descriptor
        };
}

internal static class PublicationContract
{
    public static PublicationStatusView ToView(PublicationStatus status) => status switch
    {
        PublicationStatus.Candidate => PublicationStatusView.Preparing,
        PublicationStatus.PendingProjection => PublicationStatusView.Pending,
        PublicationStatus.Active => PublicationStatusView.Active,
        PublicationStatus.Retired => PublicationStatusView.Retired,
        PublicationStatus.Failed => PublicationStatusView.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unsupported publication status.")
    };

    public static PublicationActionView ToView(PublicationAction action) => action switch
    {
        PublicationAction.Replace => PublicationActionView.Replace,
        PublicationAction.PublishSideBySide => PublicationActionView.SideBySide,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unsupported publication action.")
    };

    public static PublicationPolicySourceView ToView(PublicationPolicySource source) => source switch
    {
        PublicationPolicySource.Request => PublicationPolicySourceView.Request,
        PublicationPolicySource.Workflow => PublicationPolicySourceView.Workflow,
        PublicationPolicySource.Host => PublicationPolicySourceView.Host,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Unsupported publication policy source.")
    };

    public static PublicationTriggerChangeKindView ToView(PublicationTriggerChangeKind change) => change switch
    {
        PublicationTriggerChangeKind.Added => PublicationTriggerChangeKindView.Added,
        PublicationTriggerChangeKind.Removed => PublicationTriggerChangeKindView.Removed,
        PublicationTriggerChangeKind.Retained => PublicationTriggerChangeKindView.Retained,
        _ => throw new ArgumentOutOfRangeException(nameof(change), change, "Unsupported publication trigger change.")
    };

    public static PublicationTriggerCardinalityView ToView(PublicationTriggerCardinality cardinality) => cardinality switch
    {
        PublicationTriggerCardinality.Exclusive => PublicationTriggerCardinalityView.Exclusive,
        PublicationTriggerCardinality.FanOut => PublicationTriggerCardinalityView.FanOut,
        _ => throw new ArgumentOutOfRangeException(nameof(cardinality), cardinality, "Unsupported publication trigger cardinality.")
    };

    public static string TriggerKey(string stimulusType, string stimulusHash) =>
        $"{stimulusType.ToLowerInvariant()}:{stimulusHash}";
}

internal static class PublicationIntentContract
{
    public static PublicationAction ToModel(PublicationActionView action) => action switch
    {
        PublicationActionView.Replace => PublicationAction.Replace,
        PublicationActionView.SideBySide => PublicationAction.PublishSideBySide,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unsupported publication action.")
    };
}

/// <summary>
/// The activation source that owns a publication's target slot when it is not publishing, for example an imported or
/// mounted artifact. Publish refuses such a slot with <c>slot_owner_conflict</c>; ownership transfer is an operator action.
/// </summary>
internal sealed record PublicationSlotOwnerView(string SourceKind, string? SourceId)
{
    public static PublicationSlotOwnerView? From(WorkflowActivationSource? source) =>
        source is null ? null : new(source.Kind, source.SourceId);
}

internal sealed record PublicationTriggerClaimView(string Key, PublicationTriggerCardinalityView Cardinality)
{
    public static PublicationTriggerClaimView From(PublicationTriggerClaim claim) =>
        new(PublicationContract.TriggerKey(claim.StimulusType, claim.StimulusHash), PublicationContract.ToView(claim.Cardinality));
}

/// <param name="PreflightToken">Binds a publish request to the reviewed content, policy and slot. Valid once, for a short time.</param>
/// <param name="VersionId">The reviewed version, or <c>null</c> when a snapshot that is not a version yet was reviewed.</param>
/// <param name="CanActivate">False when <paramref name="Conflicts"/> is non-empty or <paramref name="TargetSlotOwner"/> is set.</param>
/// <param name="Conflicts">Trigger-claim conflicts only; a foreign slot owner is reported through <paramref name="TargetSlotOwner"/>.</param>
/// <param name="TargetSlotOwner">The non-publishing owner of the resolved target slot, or <c>null</c> when publishing may take it.</param>
internal sealed record PublicationPreflightView(
    string PreflightToken,
    string CandidateHash,
    string DefinitionId,
    string? VersionId,
    string SlotName,
    PublicationActionView ResolvedAction,
    PublicationPolicySourceView PolicySource,
    long? PolicyRevision,
    bool CanActivate,
    IReadOnlyCollection<PublicationTriggerClaimView> Claims,
    IReadOnlyCollection<PublicationTriggerChangeView> Triggers,
    IReadOnlyCollection<PublicationTriggerConflictView> Conflicts,
    PublicationSlotOwnerView? TargetSlotOwner)
{
    internal static PublicationPreflightView From(PublicationSnapshotReviewIssued issued, WorkflowPublicationPreflightPlan plan, string? versionId)
    {
        var resolved = plan.ResolvedAction;
        return new(
            issued.PreflightToken,
            issued.CandidateHash,
            resolved.WorkflowDefinitionId,
            versionId,
            resolved.SlotName,
            PublicationContract.ToView(resolved.Action),
            PublicationContract.ToView(resolved.PolicySource),
            resolved.PolicyRevision,
            plan.CanActivate,
            plan.CandidateClaims.Select(PublicationTriggerClaimView.From).ToArray(),
            plan.Result.Changes.Select(PublicationTriggerChangeView.From).ToArray(),
            plan.Result.Conflicts.Select(PublicationTriggerConflictView.From).ToArray(),
            PublicationSlotOwnerView.From(plan.TargetSlotOwner));
    }
}
