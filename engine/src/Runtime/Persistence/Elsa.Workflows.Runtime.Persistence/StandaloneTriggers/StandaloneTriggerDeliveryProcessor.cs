using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Claims;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.Services.Triggers;

/// <summary>Claims accepted trigger requests and delivers them one at a time, so peers never deliver the same request together.</summary>
internal sealed class StandaloneTriggerDeliveryProcessor(IRuntimePostCommitOutboxStore outbox, StandaloneTriggerDeliveryExecutor executor,
    TimeProvider clock, ILogger<StandaloneTriggerDeliveryProcessor> logger) : IRuntimePostCommitOutboxProcessor
{
    /// <summary>A deliverer that dies holding a claim keeps the request from its peers this long.</summary>
    private static readonly TimeSpan ClaimVisibilityTimeout = TimeSpan.FromMinutes(1);

    private readonly string _ownerId = $"runtime-outbox-{Guid.NewGuid():N}";

    // Renewed before each delivery, never during it (#2195): the executor works on the same scoped persistence context as
    // the outbox, so a renewal beside it would collide with its queries. A delivery that alone outlives the timeout can
    // therefore be repeated by a peer; the start identity each recipient carries makes that repeat harmless.
    private readonly FencedClaimLease<RuntimePostCommitOutboxClaim> _lease = new(outbox.RenewClaimAsync, ClaimVisibilityTimeout, clock);

    public async ValueTask<RuntimePostCommitOutboxProcessResult> ProcessAsync(int limit, CancellationToken cancellationToken = default)
    {
        var claims = await outbox.ClaimAsync(new(_ownerId, clock.GetUtcNow(), ClaimVisibilityTimeout, limit), cancellationToken);
        int delivered = 0, failed = 0, superseded = 0;
        foreach (var claim in claims)
        {
            switch (await DeliverAsync(claim, cancellationToken))
            {
                case RuntimePostCommitOutboxStatus.Delivered: delivered++; break;
                case null: superseded++; break;
                default: failed++; break;
            }
        }
        return new(delivered, failed, superseded);
    }

    public async ValueTask DeliverAsync(string outboxItemId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outboxItemId);
        var request = new RuntimePostCommitOutboxClaimRequest(_ownerId, clock.GetUtcNow(), ClaimVisibilityTimeout, limit: 1) { OutboxItemId = outboxItemId };
        foreach (var claim in await outbox.ClaimAsync(request, cancellationToken))
            await DeliverAsync(claim, cancellationToken);
    }

    /// <summary>Returns the recorded status, or <see langword="null"/> when a peer took the item over.</summary>
    private async ValueTask<RuntimePostCommitOutboxStatus?> DeliverAsync(RuntimePostCommitOutboxClaim claim, CancellationToken cancellationToken)
    {
        var run = await _lease.RunAsync(claim, async token =>
        {
            await executor.DeliverAsync(new(claim, claim.Item.StandaloneIngress.Scope), token);
            return true;
        }, cancellationToken);
        if (run.ClaimLost || run.Exception is RuntimePostCommitOutboxStaleClaimException)
        {
            LogClaimLost(claim.Item, run.Exception);
            return null;
        }

        var result = run.Exception is { } failure ? Failed(failure) : new(RuntimePostCommitOutboxStatus.Delivered, clock.GetUtcNow());
        try
        {
            await outbox.CompleteClaimAsync(run.Claim, result, cancellationToken);
        }
        catch (RuntimePostCommitOutboxStaleClaimException stale)
        {
            // The delivery outran the claim. The peer that holds the item now records its outcome, so the batch goes on.
            LogClaimLost(claim.Item, stale);
            return null;
        }
        LogResult(claim.Item, result, run.Exception);
        return result.Status;
    }

    private RuntimePostCommitOutboxDeliveryResult Failed(Exception failure) => failure is RuntimePostCommitDeliveryException delivery
        ? new(delivery.Kind == PostCommitFailureKind.Permanent ? RuntimePostCommitOutboxStatus.FailedFinal : RuntimePostCommitOutboxStatus.FailedRetryable,
            clock.GetUtcNow(), delivery.SafeSummary)
        : new(RuntimePostCommitOutboxStatus.FailedRetryable, clock.GetUtcNow(), "The trigger request is not delivered yet and will be retried.");

    private void LogResult(RuntimePostCommitOutboxItem item, RuntimePostCommitOutboxDeliveryResult result, Exception? failure)
    {
        var attempt = item.DeliveryAttemptCount + 1L;
        if (result.Status == RuntimePostCommitOutboxStatus.Delivered)
            // Debug (#2613): a successful delivery is the normal path of every request.
            logger.LogDebug(new EventId(68104, "TriggerDeliverySucceeded"),
                "Trigger request {OutboxItemId} of trigger {TriggerId} was delivered on attempt {Attempt}.",
                item.OutboxItemId, item.StandaloneIngress.TriggerId, attempt);
        else if (result.Status == RuntimePostCommitOutboxStatus.FailedRetryable)
            logger.LogWarning(new EventId(67901, "TriggerDeliveryRetryScheduled"), failure,
                "Trigger request {OutboxItemId} of trigger {TriggerId} was not delivered on attempt {Attempt}; it is retried at {NextAttemptAt}.",
                item.OutboxItemId, item.StandaloneIngress.TriggerId, attempt, result.RecordedAt + RuntimePostCommitOutboxClaimTransitions.RetryDelay);
        else
            logger.LogError(new EventId(68103, "TriggerDeliveryFailedFinal"), failure,
                "Trigger request {OutboxItemId} of trigger {TriggerId} cannot be delivered and is not retried after attempt {Attempt}.",
                item.OutboxItemId, item.StandaloneIngress.TriggerId, attempt);
    }

    private void LogClaimLost(RuntimePostCommitOutboxItem item, Exception? exception) =>
        logger.LogWarning(new EventId(68113, "TriggerDeliveryClaimLost"), exception,
            "Another worker took over trigger request {OutboxItemId} of trigger {TriggerId}; this one recorded nothing.",
            item.OutboxItemId, item.StandaloneIngress.TriggerId);
}
