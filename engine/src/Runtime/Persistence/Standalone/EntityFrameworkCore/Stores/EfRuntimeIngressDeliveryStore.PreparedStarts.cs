using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Triggers;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

internal sealed partial class EfRuntimeIngressDeliveryStore : IRuntimePreparedStartHandoff
{
    public async ValueTask<RuntimeCommittedRecipient?> CommitPreparedStartAsync(RuntimeDeliverySourceContext source, string recipientId,
        CancellationToken cancellationToken = default)
    {
        RequirePreparedStarts();
        var item = await ReadSourceAsync(source, cancellationToken);
        var recipient = item.SubscriptionDelivery.Recipients.SingleOrDefault(candidate => candidate.RecipientId == recipientId) ??
            throw new InvalidDataException("The prepared dispatch recipient was not accepted.");
        var progress = Progress(item);
        if (progress.Phase == RuntimeRecipientPhase.CancelledBeforeDispatch) return null;
        var seal = progress.Seal ?? CreateSeal(item, recipient);
        var committed = progress.Seal is null ? await CommitDispatchAsync(source, seal, recipient, cancellationToken) : item;
        return Progress(committed).Phase == RuntimeRecipientPhase.CancelledBeforeDispatch ? null :
            ReadPreparedStart(committed, new(seal.SourceOutboxItemId, seal.SourceFingerprint,
                seal.SelectionFingerprint, source.Scope, recipientId, seal.Fingerprint)).Committed;

        RuntimeRecipientProgress Progress(RuntimePostCommitOutboxItem current) =>
            current.SubscriptionDelivery.Progress.Single(state => state.RecipientId == recipientId);
    }

    internal static RuntimeDispatchSeal CreateSeal(RuntimePostCommitOutboxItem item, RuntimeSubscriptionRecipient recipient) =>
        new(item.OutboxItemId, item.SourceFingerprint, item.SubscriptionDelivery.SelectionFingerprint, recipient.RecipientId,
            recipient.Fingerprint, recipient.StartIdentity, item.RecordedAt);

    private async ValueTask<RuntimePostCommitOutboxItem> CommitDispatchAsync(RuntimeDeliverySourceContext source, RuntimeDispatchSeal seal,
        RuntimeSubscriptionRecipient recipient, CancellationToken cancellationToken)
    {
        if (await executables.FindAsync(recipient.Material.ArtifactId, cancellationToken) is not { InputContract: { } contract } material ||
            material.Identity != recipient.Material || RuntimeIngressAdmission.ComputeInputContractFingerprint(contract) != recipient.InputContractFingerprint)
            throw new InvalidDataException("The accepted executable or its input contract is no longer available.");
        return await MutateAsync(source, item =>
        {
            var progress = item.SubscriptionDelivery.Progress.Single(state => state.RecipientId == recipient.RecipientId);
            if (progress.Phase == RuntimeRecipientPhase.CancelledBeforeDispatch) return item;
            if (!recipients!.Selects(item.StandaloneIngress, recipient) || recipient.Partition.Value != recipient.StartIdentity.Scope.Value ||
                item.SubscriptionDelivery.WaitCandidate is null == recipients.SelectsDetachedWaits(item.StandaloneIngress))
                throw new NotSupportedException("The engine of this host cannot deliver this accepted request.");
            return SavePreparedStart(item, progress.CommitDispatch(seal));
        }, cancellationToken);
    }

    public async ValueTask<(long Generation, bool Disarmed)?> ReadPreparedStartAttemptAsync(RuntimeCommittedRecipientAuthority authority,
        CancellationToken cancellationToken = default)
    {
        RequirePreparedStarts();
        var committed = await ReadCommittedRecipientAsync(authority, cancellationToken);
        var attempt = ReadPreparedStart(committed.Item, authority).Progress.PreparedStartAttempt;
        return attempt is null ? null : (attempt.Generation, attempt.Disarmed);
    }

    /// <summary>Binds the exact offer received from the configured owner before the protection callback returns.</summary>
    /// <remarks>The caller captures the prior generation before requesting preparation. Binding never substitutes a newer offer.</remarks>
    public async ValueTask<long?> TryBindPreparedStartAsync(RuntimeDeliverySourceContext source,
        RuntimeCommittedRecipientAuthority authority, long previousGeneration, string tenant, string actorReference, string issuance,
        CancellationToken cancellationToken = default)
    {
        RequirePreparedStarts();
        ArgumentOutOfRangeException.ThrowIfNegative(previousGeneration);
        var prepared = new RuntimePreparedStartIdentity(tenant, actorReference, issuance);
        var proposed = new RuntimePreparedStartAttempt(checked(previousGeneration + 1), prepared, disarmed: false);
        var saved = await MutateAsync(source, item =>
        {
            var (committed, progress) = ReadPreparedStart(item, authority);
            if (prepared.Tenant != (committed.Recipient.TenantId ?? PersistenceScope.DefaultValue))
                throw new InvalidDataException("The prepared offer differs from the accepted recipient tenant.");
            if (progress.Phase != RuntimeRecipientPhase.DispatchCommitted ||
                (progress.PreparedStartAttempt?.Generation ?? 0) != previousGeneration || !proposed.Follows(progress.PreparedStartAttempt))
                return item;
            return SavePreparedStart(item, progress.WithPreparedStartAttempt(proposed));
        }, cancellationToken);
        var actual = ReadPreparedStart(saved, authority).Progress;
        return actual.Phase == RuntimeRecipientPhase.DispatchCommitted && actual.PreparedStartAttempt == proposed ? proposed.Generation : null;
    }

    /// <summary>Reconciles only the recorded attempt and retains its exact positive actor receipt.</summary>
    public async ValueTask<RuntimePostCommitOutboxItem> ReconcilePreparedStartAsync(RuntimeDeliverySourceContext source,
        RuntimeCommittedRecipientAuthority authority, long generation,
        CancellationToken cancellationToken = default)
    {
        var observer = RequirePreparedStarts();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(generation);
        var current = await ReadSourceAsync(source, cancellationToken);
        var (committed, progress) = ReadPreparedStart(current, authority);
        if (progress.Phase != RuntimeRecipientPhase.DispatchCommitted ||
            progress.PreparedStartAttempt is not { Disarmed: false } expected || expected.Generation != generation)
            return current;

        // Provider evidence is monotone. Observe outside the Runtime transaction, then recheck claim and attempt
        // before either saving the receipt or enabling a subsequent preparation.
        var proof = await observer.ObserveAsync(new(source.Scope, committed.Recipient.TenantId),
            expected.Identity.ActorReference, expected.Identity.Issuance, cancellationToken);
        if (proof == RuntimePreparedStartProof.Unresolved) return current;
        return await MutateAsync(source, item =>
        {
            var (actual, state) = ReadPreparedStart(item, authority);
            if (state.Phase != RuntimeRecipientPhase.DispatchCommitted || state.PreparedStartAttempt != expected)
                return item;
            return proof switch
            {
                RuntimePreparedStartProof.Accepted => SavePreparedStart(item, state.AcceptTarget(new(
                    actual.Recipient.RecipientId, actual.Seal.Fingerprint, actual.Recipient.StartIdentity, actual.Recipient.Material,
                    expected.Identity.ActorReference, time.GetUtcNow()))),
                RuntimePreparedStartProof.Disarmed => SavePreparedStart(item, state.WithPreparedStartAttempt(
                    new(expected.Generation, expected.Identity, disarmed: true))),
                _ => throw new InvalidDataException("The selected Foundation owner returned an unknown prepared start proof.")
            };
        }, cancellationToken);
    }

    public async ValueTask<RuntimePostCommitOutboxItem> RefusePreparedStartAsync(RuntimeDeliverySourceContext source,
        RuntimeCommittedRecipientAuthority authority, CancellationToken cancellationToken = default)
    {
        RequirePreparedStarts();
        return await MutateAsync(source, item =>
        {
            var progress = ReadPreparedStart(item, authority).Progress;
            return progress.IsSettled ? item : SavePreparedStart(item, progress.RefuseTarget());
        }, cancellationToken);
    }

    private IRuntimePreparedStartAttemptProof RequirePreparedStarts() =>
        preparedStarts ?? throw new NotSupportedException("Prepared start attempt reconciliation is available only in private qualification.");

    private static (RuntimeCommittedRecipient Committed, RuntimeRecipientProgress Progress) ReadPreparedStart(
        RuntimePostCommitOutboxItem item, RuntimeCommittedRecipientAuthority authority)
    {
        ArgumentNullException.ThrowIfNull(authority);
        var committed = RuntimeIngressAdmissionValidation.Committed(item, authority);
        return (committed, item.SubscriptionDelivery.Progress.Single(progress => progress.RecipientId == authority.RecipientId));
    }

    private static RuntimePostCommitOutboxItem SavePreparedStart(RuntimePostCommitOutboxItem item, RuntimeRecipientProgress progress) =>
        item.WithSubscriptionDelivery(item.SubscriptionDelivery.WithProgress(progress));
}
