using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;

namespace Elsa.Workflows.Runtime.Services.Triggers;

/// <summary>Hands every accepted recipient of one claimed trigger request to the engine.</summary>
internal sealed class StandaloneTriggerDeliveryExecutor(IRuntimeIngressDeliveryStore store, TimeProvider clock,
    IWorkflowExecutableStartPolicy policy, IRuntimePreparedStandaloneRecipient? recipients = null)
{
    public async ValueTask DeliverAsync(RuntimeDeliverySourceContext source, CancellationToken cancellationToken = default)
    {
        // A host can stop serving standalone starts while requests it accepted earlier are still stored.
        if (recipients is null) throw new NotSupportedException("This host does not serve standalone starts, so it cannot deliver the accepted request.");
        var item = await store.ReadSourceAsync(source, cancellationToken);
        // Waits remain owed once the source is accepted, including when a later root policy or cancellation prevents every start.
        try { await recipients.PrepareSourceAsync(source, cancellationToken); }
        catch (RuntimePostCommitDeliveryException failure) when (failure.Kind == PostCommitFailureKind.Permanent)
        {
            foreach (var pending in item.SubscriptionDelivery.Progress.Where(progress => progress.Phase == RuntimeRecipientPhase.Pending))
                await store.RecordRecipientFailureAsync(source, pending.RecipientId, RuntimeRecipientRecoveryState.BlockedCapability,
                    failure.Code, null, cancellationToken);
            throw;
        }

        var failures = new List<Exception>();
        foreach (var recipient in item.SubscriptionDelivery.Recipients)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                item = await store.ReadSourceAsync(source, cancellationToken);
                var phase = Phase(item, recipient);
                if (IsSettled(phase)) continue;
                if (phase == RuntimeRecipientPhase.Pending) await CheckPolicyAsync(recipient, cancellationToken);
                item = await recipients.DeliverAsync(source, recipient.RecipientId, cancellationToken);
                if (!IsSettled(Phase(item, recipient)))
                    throw new IOException("The prepared target has no committed acceptance evidence yet.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (RuntimePostCommitOutboxStaleClaimException) { throw; }
            catch (Exception exception)
            {
                failures.Add(exception);
                var (state, code) = exception switch
                {
                    NotSupportedException => (RuntimeRecipientRecoveryState.BlockedCapability, "target-capability-unavailable"),
                    TriggerOperationException { Code: "target-start-policy-denied" } denied => (RuntimeRecipientRecoveryState.BlockedPolicy, denied.Code),
                    _ => (RuntimeRecipientRecoveryState.RetryWaiting, "target-delivery-unconfirmed")
                };
                await store.RecordRecipientFailureAsync(source, recipient.RecipientId, state, code,
                    clock.GetUtcNow() + RuntimePostCommitOutboxClaimTransitions.RetryDelay, cancellationToken);
            }
        }
        if (failures.Count != 0)
            throw new TriggerOperationException("accepted-delivery-pending", "One or more accepted deliveries still require recovery.",
                innerException: new AggregateException(failures));
    }

    private static RuntimeRecipientPhase Phase(RuntimePostCommitOutboxItem item, RuntimeSubscriptionRecipient recipient) =>
        item.SubscriptionDelivery.Progress.Single(progress => progress.RecipientId == recipient.RecipientId).Phase;

    private static bool IsSettled(RuntimeRecipientPhase phase) =>
        phase is RuntimeRecipientPhase.TargetAccepted or RuntimeRecipientPhase.CancelledBeforeDispatch;

    private async ValueTask CheckPolicyAsync(RuntimeSubscriptionRecipient recipient, CancellationToken ct)
    {
        var decision = await policy.EvaluateAsync(new(recipient.Material, WorkflowExecutableStartAuthorityKind.StandaloneTrigger,
            recipient.Authority.SystemIdentity, recipient.Authority, WorkflowRunKind.PublishedRun, recipient.TenantId, recipient.Partition), ct);
        if (!decision.IsAllowed) throw new TriggerOperationException("target-start-policy-denied", "The current host policy blocks this accepted recipient.");
    }
}
