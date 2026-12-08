using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Exceptions;

namespace Elsa.Workflows.Runtime.Services.Checkpoints;

/// <summary>
/// Single source of truth for translating a checkpoint commit's post-commit intents into pending outbox
/// items. The committer uses this to fold the items into the applied change-set so every persistence
/// provider applies them through the same uniform path — no provider re-derives item identity or lifecycle.
/// </summary>
public static class RuntimePostCommitOutboxItems
{
    /// <summary>Deterministic outbox item id for an intent within a commit. Stable across providers and replays.</summary>
    public static string OutboxItemId(string commitId, RuntimePostCommitIntent intent) =>
        OutboxItemId(commitId, intent.IntentId);

    /// <summary>Deterministic outbox item id when only the stable intent id is available.</summary>
    public static string OutboxItemId(string commitId, string intentId)
        => RuntimePostCommitOutboxIdentity.CreateLogicalValue(commitId, intentId);

    /// <summary>Builds the pending outbox item for a single intent.</summary>
    public static RuntimePostCommitOutboxItem CreatePending(RuntimeCheckpointCommit commit, RuntimePostCommitIntent intent) =>
        CreatePending(commit, intent, []);

    /// <summary>Builds a pending item using the policy contributed for the intent kind.</summary>
    public static RuntimePostCommitOutboxItem CreatePending(
        RuntimeCheckpointCommit commit,
        RuntimePostCommitIntent intent,
        IEnumerable<RuntimePostCommitIntentHandlerContribution> contributions) =>
        CreatePending(commit, intent, contributions, null);

    /// <summary>Records actual commit-time scope for an explicitly required-source handler, without choosing recipients.</summary>
    public static RuntimePostCommitOutboxItem CreatePending(RuntimeCheckpointCommit commit, RuntimePostCommitIntent intent,
        IEnumerable<RuntimePostCommitIntentHandlerContribution> contributions, PersistenceScope? sourceScope)
    {
        ArgumentNullException.ThrowIfNull(commit);
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(contributions);
        var materialized = contributions.ToArray();
        ValidateContributions(materialized);
        var contribution = materialized.FirstOrDefault(item => item.IntentKind == intent.Kind);
        if (contribution?.SourceKind == RuntimeDeliverySourceKind.StandaloneIngress)
            throw new InvalidOperationException("A standalone source contribution cannot be produced by a workflow checkpoint intent.");
        var required = intent.HistoryCausation is not null || contribution?.RequiresDurableSource == true;
        if (required && sourceScope is null)
            throw new RuntimePostCommitSourceBoundaryException(null, intent.Kind,
                new InvalidOperationException("A required-source write needs authoritative persistence scope."), false);
        return new(OutboxItemId(commit.CommitId, intent), intent, RuntimePostCommitOutboxStatus.Pending,
            intent.RecordedAt, AvailableAt(commit, intent), ResolveRetryPolicy(intent.Kind, materialized),
            0, null, null, null, null, commit.Metadata, 0, null, contribution?.StimulusDeliveryProtocolVersion, required ? sourceScope : null, null,
            null, contribution?.SubscriptionDeliveryProtocolVersion, null);
    }

    /// <summary>
    /// When the intent's item becomes deliverable: at the commit, or at the intent's due time when that is later (R-7,
    /// spec 261). Every store and the coalescing overlay already refuse to deliver a pending item before this time.
    /// </summary>
    public static DateTimeOffset AvailableAt(RuntimeCheckpointCommit commit, RuntimePostCommitIntent intent) =>
        intent.IsDelayedPast(commit.Checkpoint.OccurredAt) ? intent.NotBefore!.Value : commit.Checkpoint.OccurredAt;

    /// <summary>Builds the pending outbox change-set entries for all of a commit's post-commit intents.</summary>
    public static IReadOnlyCollection<RuntimeStateChange<RuntimePostCommitOutboxItem>> CreatePendingChanges(RuntimeCheckpointCommit commit) =>
        CreatePendingChanges(commit, []);

    public static IReadOnlyCollection<RuntimeStateChange<RuntimePostCommitOutboxItem>> CreatePendingChanges(
        RuntimeCheckpointCommit commit,
        IEnumerable<RuntimePostCommitIntentHandlerContribution> contributions) =>
        CreatePendingChanges(commit, contributions, null);

    public static IReadOnlyCollection<RuntimeStateChange<RuntimePostCommitOutboxItem>> CreatePendingChanges(
        RuntimeCheckpointCommit commit, IEnumerable<RuntimePostCommitIntentHandlerContribution> contributions,
        PersistenceScope? sourceScope)
    {
        ArgumentNullException.ThrowIfNull(commit);
        ArgumentNullException.ThrowIfNull(contributions);
        var materialized = contributions.ToArray();
        ValidateContributions(materialized);
        return
        commit.PostCommitIntents
            .Select(intent =>
            {
                var item = CreatePending(commit, intent, materialized, sourceScope);
                return new RuntimeStateChange<RuntimePostCommitOutboxItem>(
                    item.OutboxItemId,
                    RuntimeStateChangeOperation.Upsert,
                    item,
                    commit.Metadata);
            })
            .ToArray();
    }

    internal static HashSet<string> RequiredSourceKinds(IEnumerable<RuntimePostCommitIntentHandlerContribution> contributions)
    {
        ArgumentNullException.ThrowIfNull(contributions);
        var materialized = contributions.ToArray();
        ValidateContributions(materialized);
        return materialized.Where(item => item.RequiresDurableSource).Select(item => item.IntentKind).ToHashSet(StringComparer.Ordinal);
    }

    private static RuntimePostCommitRetryPolicy ResolveRetryPolicy(
        string intentKind,
        IEnumerable<RuntimePostCommitIntentHandlerContribution> contributions) =>
        contributions.FirstOrDefault(contribution => StringComparer.Ordinal.Equals(contribution.IntentKind, intentKind))?.RetryPolicy
        ?? RuntimePostCommitRetryPolicy.None;

    private static void ValidateContributions(IReadOnlyCollection<RuntimePostCommitIntentHandlerContribution> contributions)
    {
        foreach (var group in contributions.GroupBy(contribution => contribution.IntentKind, StringComparer.Ordinal))
        {
            var first = group.First();
            if (group.Any(contribution =>
                    contribution.HandlerType != first.HandlerType ||
                    !contribution.RetryPolicy.IsEquivalentTo(first.RetryPolicy) ||
                    contribution.RequiresDurableSource != first.RequiresDurableSource ||
                    contribution.StimulusDeliveryProtocolVersion != first.StimulusDeliveryProtocolVersion ||
                    contribution.SourceKind != first.SourceKind || contribution.SubscriptionDeliveryProtocolVersion != first.SubscriptionDeliveryProtocolVersion))
            {
                throw new InvalidOperationException(
                    $"Runtime post-commit intent kind '{group.Key}' has conflicting handler or retry-policy contributions.");
            }
        }
    }
}
