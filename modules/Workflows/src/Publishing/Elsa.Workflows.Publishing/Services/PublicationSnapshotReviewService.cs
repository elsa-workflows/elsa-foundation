using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Design.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Creates short-lived, single-use review tokens that bind an authored candidate snapshot to the policy and slot
/// authority observed by publication preflight. The token itself is opaque; no authored content is exposed in it.
/// </summary>
internal sealed class PublicationSnapshotReviewService(TimeProvider timeProvider, IPublicationSnapshotReviewStore store)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private const int CleanupBatchSize = 128;

    public string ComputeCandidateHash(
        WorkflowDefinitionState state,
        IEnumerable<DesignMetadataRecord> layout)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(layout);
        var snapshot = JsonHashInput.ProjectOpaqueClr(
            new PublicationCandidateSnapshot(
                state,
                layout.OrderBy(record => record.NodeId, StringComparer.Ordinal).ToArray()),
            value => value switch
            {
                WorkflowDefinitionState authored => new { authored.Variables, authored.RootActivity, authored.Inputs, authored.Outputs, authored.StrategyOptions },
                InputDefinition { DefaultValue: not null } input => new WorkflowInputWithDefault(input),
                _ => null
            });
        return $"sha256:{JsonHashInput.Hash(snapshot)}";
    }

    public async ValueTask<PublicationSnapshotReviewIssued> IssueAsync(
        string candidateHash,
        WorkflowPublicationPreflightPlan plan,
        PublicationAction? requestedAction = null,
        string? requestedSlotName = null,
        string? requestedExpectedPublicationId = null,
        string? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateHash);
        ArgumentNullException.ThrowIfNull(plan);
        var resolved = plan.ResolvedAction;
        var now = timeProvider.GetUtcNow();
        await store.DeleteExpiredAsync(now, CleanupBatchSize, cancellationToken);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
            var review = new PublicationSnapshotReview(
                token,
                candidateHash,
                resolved.WorkflowDefinitionId,
                resolved.Action,
                resolved.SlotName,
                resolved.PolicySource,
                resolved.PolicyRevision,
                requestedAction,
                requestedSlotName,
                requestedExpectedPublicationId,
                plan.Slot?.Revision ?? 0,
                plan.Slot?.ActiveActivationId,
                tenantId,
                now.Add(Lifetime));
            if (await store.TryAddAsync(review, cancellationToken))
                return new(token, candidateHash);
        }
        throw new InvalidOperationException("Unable to create a unique publication snapshot review token.");
    }

    public async ValueTask<PublicationSnapshotReview> GetAsync(
        string preflightToken,
        string? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(preflightToken);
        var review = await store.FindAsync(preflightToken, cancellationToken);
        if (review is null || review.ExpiresAt <= timeProvider.GetUtcNow() ||
            !StringComparer.Ordinal.Equals(review.TenantId, tenantId))
        {
            if (review?.ExpiresAt <= timeProvider.GetUtcNow())
                await store.TryConsumeAsync(preflightToken, cancellationToken);
            throw PublicationSnapshotReviewException.Stale();
        }

        return review;
    }

    public void ValidateRequestedIntent(
        PublicationSnapshotReview review,
        PublicationAction? action,
        string? slotName,
        string? expectedPublicationId)
    {
        ArgumentNullException.ThrowIfNull(review);
        if (action != review.RequestedAction ||
            !StringComparer.Ordinal.Equals(slotName, review.RequestedSlotName) ||
            !StringComparer.Ordinal.Equals(expectedPublicationId, review.RequestedExpectedPublicationId))
            throw PublicationSnapshotReviewException.Stale();
    }

    public async ValueTask ValidateAndConsumeAsync(
        string preflightToken,
        string candidateHash,
        WorkflowPublicationPreflightPlan currentPlan,
        string? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        var review = await GetAsync(preflightToken, tenantId, cancellationToken);
        var resolved = currentPlan.ResolvedAction;
        var isCurrent = StringComparer.Ordinal.Equals(review.CandidateHash, candidateHash) &&
                        StringComparer.Ordinal.Equals(review.DefinitionId, resolved.WorkflowDefinitionId) &&
                        review.Action == resolved.Action &&
                        StringComparer.Ordinal.Equals(review.SlotName, resolved.SlotName) &&
                        review.PolicySource == resolved.PolicySource &&
                        review.PolicyRevision == resolved.PolicyRevision &&
                        review.SlotRevision == (currentPlan.Slot?.Revision ?? 0) &&
                        StringComparer.Ordinal.Equals(review.ActivePublicationId, currentPlan.Slot?.ActiveActivationId);
        if (!isCurrent || !await store.TryConsumeAsync(preflightToken, cancellationToken))
            throw PublicationSnapshotReviewException.Stale();
    }

    private sealed record PublicationCandidateSnapshot(
        WorkflowDefinitionState State,
        IReadOnlyCollection<DesignMetadataRecord> Layout);

    // The default converter preserves a present JSON null. Project the value as raw JSON and keep the
    // rest of the input's ordinary hash shape. Inputs without a default stay on the ordinary path.
    private sealed class WorkflowInputWithDefault(InputDefinition input)
    {
        public string ReferenceKey => input.ReferenceKey;
        public string Name => input.Name;
        public TypeReference Type => input.Type;
        public string? StorageDriverType => input.StorageDriverType;
        public string DisplayName => input.DisplayName;
        public string? Category => input.Category;
        public bool IsNullable => input.IsNullable;
        public bool? IsBrowsable => input.IsBrowsable;
        public bool? IsSerializable => input.IsSerializable;
        public string? Description => input.Description;
        public float Order => input.Order;
        public string? UiHint => input.UiHint;
        public JsonElement? PropertyInfo => input.PropertyInfo;
        public JsonElement? UISpecifications => input.UISpecifications;
        public bool IsRequired => input.IsRequired;
        public JsonElement? DefaultValue => input.DefaultValue;
        public string? DefaultSyntax => input.DefaultSyntax;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsSensitive => input.IsSensitive;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsCredential => input.IsCredential;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Tier => input.Tier;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ConnectionType => input.ConnectionType;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? VariableAccess => input.VariableAccess;
    }
}

internal sealed record PublicationSnapshotReviewIssued(string PreflightToken, string CandidateHash);

public sealed class PublicationSnapshotReviewException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;

    public static PublicationSnapshotReviewException Stale() =>
        new(PublicationFailureCodes.PublicationSnapshotStale, "The publication snapshot review is stale or does not match this publish request.");
}
