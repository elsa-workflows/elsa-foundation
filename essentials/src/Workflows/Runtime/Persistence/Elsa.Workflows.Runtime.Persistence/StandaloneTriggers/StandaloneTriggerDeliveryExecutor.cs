using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;

namespace Elsa.Workflows.Runtime.Services.Triggers;

internal sealed class StandaloneTriggerDeliveryExecutor(IRuntimeIngressDeliveryStore store,
    IEnumerable<IStandaloneTriggerRuntimeTarget> targets, TimeProvider clock, IWorkflowExecutableStartPolicy policy,
    IRuntimeIngressWaitTarget? waitTarget = null, IRuntimePreparedStandaloneRecipient? prepared = null,
    IRuntimePreparedRequestAdapter? requests = null) : IRuntimeDeliverySourceExecutor
{
    private readonly IReadOnlyDictionary<string, IStandaloneTriggerRuntimeTarget> targets = targets.ToDictionary(x => x.ModelKey, StringComparer.Ordinal);

    public async ValueTask HandleAsync(RuntimeDeliverySourceContext source, CancellationToken cancellationToken = default)
    {
        var item = await store.ReadSourceAsync(source, cancellationToken);
        var selection = item.SubscriptionDelivery ?? throw new InvalidDataException("A standalone source has no accepted cohort.");
        var requiresPrepared = item.StandaloneIngress is { } standalone && PreparedStandaloneAdmission.IsMarked(standalone);
        if (requiresPrepared)
        {
            PreparedStandaloneAdmission.RequireSource(item, requests);
            if (prepared is null) throw new NotSupportedException("The accepted source's Foundation handoff is unavailable.");
            // Waits remain owed once the source is accepted, including when a later root policy or cancellation prevents every start.
            try { await prepared.PrepareSourceAsync(source, cancellationToken); }
            catch (RuntimePostCommitDeliveryException failure) when (failure.Kind == PostCommitFailureKind.Permanent)
            {
                foreach (var pending in selection.Progress.Where(progress => progress.Phase == RuntimeRecipientPhase.Pending))
                    await store.RecordRecipientFailureAsync(source, pending.RecipientId, RuntimeRecipientRecoveryState.BlockedCapability,
                        failure.Code, null, cancellationToken);
                throw;
            }
        }
        var blocksOrdinaryWaits = selection.WaitDelivery is not null &&
            (!PreparedStandaloneWaitCohort.HasVerifiedEmptyWaits(item) ||
                item.StandaloneIngress is not { } captured || prepared?.SelectsDetachedWaits(captured) != true) &&
            selection.Recipients.Any(recipient =>
            UsesPrepared(item, recipient, selection.Progress.Single(progress => progress.RecipientId == recipient.RecipientId)));
        var failures = new List<Exception>();
        foreach (var recipient in selection.Recipients)
        {
            cancellationToken.ThrowIfCancellationRequested();
            item = await store.ReadSourceAsync(source, cancellationToken);
            var progress = item.SubscriptionDelivery!.Progress.Single(x => x.RecipientId == recipient.RecipientId);
            if (progress.Phase is RuntimeRecipientPhase.TargetAccepted or RuntimeRecipientPhase.CancelledBeforeDispatch) continue;
            try
            {
                if (UsesPrepared(item, recipient, progress))
                {
                    if (prepared is null || blocksOrdinaryWaits)
                        throw new NotSupportedException("The selected standalone handoff cannot deliver this source cohort.");
                    if (progress.Phase == RuntimeRecipientPhase.Pending)
                        await CheckPolicyAsync(recipient, cancellationToken);
                    item = await prepared.DeliverAsync(source, recipient.RecipientId, cancellationToken);
                    var settled = item.SubscriptionDelivery!.Progress.Single(state => state.RecipientId == recipient.RecipientId);
                    if (settled.Phase is not (RuntimeRecipientPhase.TargetAccepted or RuntimeRecipientPhase.CancelledBeforeDispatch))
                        throw new IOException("The prepared target has no committed acceptance evidence yet.");
                    continue;
                }
                if (requiresPrepared || !targets.TryGetValue(recipient.ModelKey, out var target))
                    throw new NotSupportedException("The accepted target's runtime adapter is unavailable.");
                if (progress.Phase == RuntimeRecipientPhase.Pending)
                {
                    await CheckPolicyAsync(recipient, cancellationToken);
                    var proposed = await target.PrepareDispatchAsync(item, recipient, cancellationToken);
                    item = await store.CommitDispatchAsync(source, proposed, cancellationToken);
                    progress = item.SubscriptionDelivery!.Progress.Single(x => x.RecipientId == recipient.RecipientId);
                    // A concurrent cancellation can win while command preparation is still side-effect free.
                    if (progress.Phase == RuntimeRecipientPhase.CancelledBeforeDispatch) continue;
                }
                var seal = progress.Seal ?? throw new InvalidDataException("Committed dispatch responsibility has no seal.");
                var receipt = await target.ReconcileAsync(item, recipient, seal, cancellationToken);
                if (receipt is null)
                {
                    await CheckPolicyAsync(recipient, cancellationToken);
                    await target.DispatchAsync(item, recipient, seal, cancellationToken);
                    receipt = await target.ReconcileAsync(item, recipient, seal, cancellationToken);
                }
                if (receipt is null) throw new IOException("The target has not yet provided physical acceptance evidence.");
                item = await store.RecordReceiptAsync(source, receipt, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (RuntimePostCommitOutboxStaleClaimException) { throw; }
            catch (Exception exception)
            {
                failures.Add(exception);
                await store.RecordRecipientFailureAsync(source, recipient.RecipientId,
                    exception is NotSupportedException ? RuntimeRecipientRecoveryState.BlockedCapability :
                        exception is TriggerOperationException { Code: "target-start-policy-denied" } ? RuntimeRecipientRecoveryState.BlockedPolicy : RuntimeRecipientRecoveryState.RetryWaiting,
                    exception is NotSupportedException ? "target-capability-unavailable" :
                        exception is TriggerOperationException { Code: "target-start-policy-denied" } ? "target-start-policy-denied" : "target-delivery-unconfirmed",
                    clock.GetUtcNow().AddSeconds(5), cancellationToken);
            }
        }
        // Ordinary waits were captured before any new root could create another matching wait.
        // Their responsibility survives cancellation or failure of every selected new root.
        foreach (var recipient in selection.WaitDelivery?.Recipients ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            item = await store.ReadSourceAsync(source, cancellationToken);
            var progress = item.SubscriptionDelivery!.WaitDelivery!.Progress.Single(x => x.WaitId == recipient.WaitId);
            if (progress.Phase == RuntimeIngressWaitPhase.TargetAccepted) continue;
            try
            {
                if (blocksOrdinaryWaits || waitTarget is null)
                    throw new NotSupportedException("The ordinary wait runtime adapter is unavailable for this source cohort.");
                if (progress.Phase == RuntimeIngressWaitPhase.Pending)
                {
                    var proposed = await waitTarget.PrepareDispatchAsync(item, recipient, cancellationToken);
                    item = await store.CommitWaitDispatchAsync(source, proposed, cancellationToken);
                    progress = item.SubscriptionDelivery!.WaitDelivery!.Progress.Single(x => x.WaitId == recipient.WaitId);
                }
                var seal = progress.Seal ?? throw new InvalidDataException("Committed ordinary wait responsibility has no seal.");
                var receipt = await waitTarget.ReconcileAsync(item, recipient, seal, cancellationToken);
                if (receipt is null)
                {
                    await waitTarget.DispatchAsync(item, recipient, seal, cancellationToken);
                    receipt = await waitTarget.ReconcileAsync(item, recipient, seal, cancellationToken);
                }
                if (receipt is null) throw new IOException("The ordinary wait has no physical resume acceptance or positive retirement evidence.");
                item = await store.RecordWaitReceiptAsync(source, receipt, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (RuntimePostCommitOutboxStaleClaimException) { throw; }
            catch (Exception exception)
            {
                failures.Add(exception);
                await store.RecordWaitFailureAsync(source, recipient.WaitId,
                    exception is NotSupportedException ? RuntimeRecipientRecoveryState.BlockedCapability : RuntimeRecipientRecoveryState.RetryWaiting,
                    exception is NotSupportedException ? "wait-capability-unavailable" : "wait-delivery-unconfirmed",
                    clock.GetUtcNow().AddSeconds(5), cancellationToken);
            }
        }
        if (failures.Count != 0)
            throw new TriggerOperationException("accepted-delivery-pending", "One or more accepted deliveries still require recovery.",
                innerException: new AggregateException(failures));
        item = await store.ReadSourceAsync(source, cancellationToken);
        if (item.SubscriptionDelivery?.IsSettled != true)
            throw new InvalidDataException("The source cannot complete before every accepted recipient is transferred or cancelled.");
    }

    private bool UsesPrepared(RuntimePostCommitOutboxItem item, RuntimeSubscriptionRecipient recipient, RuntimeRecipientProgress progress) =>
        progress.Seal?.Version == RuntimeDispatchSeal.PreparedStartQualificationVersion ||
        progress.Phase == RuntimeRecipientPhase.Pending && item.StandaloneIngress is { } standalone &&
            prepared?.Selects(standalone, recipient) == true;

    private async ValueTask CheckPolicyAsync(RuntimeSubscriptionRecipient recipient, CancellationToken ct)
    {
        var decision = await policy.EvaluateAsync(new(recipient.Material, WorkflowExecutableStartAuthorityKind.StandaloneTrigger,
            recipient.Authority.SystemIdentity, recipient.Authority, WorkflowRunKind.PublishedRun, recipient.TenantId, recipient.Partition), ct);
        if (!decision.IsAllowed) throw new TriggerOperationException("target-start-policy-denied", "The current host policy blocks this accepted recipient.");
    }
}
