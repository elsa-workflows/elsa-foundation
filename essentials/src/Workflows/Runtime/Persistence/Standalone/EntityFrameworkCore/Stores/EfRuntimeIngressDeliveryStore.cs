using System.Transactions;
using IsolationLevel = System.Data.IsolationLevel;
using Elsa.Persistence.EntityFramework;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Services.Triggers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

internal sealed partial class EfRuntimeIngressDeliveryStore(RuntimeDbContext context, IStandaloneTriggerStore resources,
    IRuntimePostCommitOutboxStore outbox, IWorkflowActivationAuthority slots, IWorkflowExecutableStore executables,
    IWorkflowExecutableSourceReferenceStore references,
    IWorkflowExecutableRootWriteLeaseManager leases, IPersistenceAccessContextAccessor access, TimeProvider time,
    IRecurringTriggerScheduleStore? schedules = null,
    IRuntimePreparedStartAttemptProof? preparedStarts = null,
    IRuntimePreparedStandaloneRecipient? recipients = null) : IRuntimeIngressDeliveryStore
{
    public ValueTask<RuntimeIngressAdmissionReceipt?> FindAcceptedAsync(TriggerScope scope, string sourceOutboxItemId,
        string requestFingerprint, CancellationToken cancellationToken = default) =>
        EfTriggerBoundary.RunAsync(() => FindAcceptedAsyncCore(scope, sourceOutboxItemId, requestFingerprint, cancellationToken), scope?.Persistence.Value, sourceOutboxItemId);

    public ValueTask<RuntimeIngressAdmissionReceipt> AdmitAsync(RuntimeIngressAdmissionRequest request, CancellationToken cancellationToken = default) =>
        EfTriggerBoundary.RunAsync(() => AdmitAsyncCore(request, cancellationToken), request?.Scope?.Persistence.Value, request?.Candidate?.OutboxItemId);

    public ValueTask<RuntimeCommittedRecipient> ReadCommittedRecipientAsync(RuntimeCommittedRecipientAuthority authority,
        CancellationToken cancellationToken = default) =>
        EfTriggerBoundary.RunAsync(() => ReadCommittedRecipientAsyncCore(authority, cancellationToken), authority?.Scope.Value, authority?.SourceOutboxItemId);

    public bool SupportsAdmission
    {
        get
        {
            if (resources is not EfStandaloneTriggerStore resourceStore || !ReferenceEquals(resourceStore.Context, context) ||
                outbox is not EfRuntimePostCommitOutboxStore sourceStore || slots is not EfWorkflowActivationAuthority authority ||
                !ReferenceEquals(authority.Context, context) || executables.GetMaterialStore() is not EfWorkflowExecutableStore material ||
                !ReferenceEquals(material.Context, context) || references is not EfWorkflowExecutableSourceReferenceStore sourceReferences ||
                !ReferenceEquals(sourceReferences.Context, context) || !context.Database.IsRelational() ||
                !RuntimeSchemaWriteVersion.SupportsIngress(context)) return false;
            if (preparedStarts is null || recipients is null ||
                context.Database.ProviderName is not ("Microsoft.EntityFrameworkCore.Sqlite" or "Npgsql.EntityFrameworkCore.PostgreSQL"))
                return false;
            var scope = access.Current.RequireScope();
            return sourceStore.Uses(context, scope) && authority.AccessContext.RequireScope() == scope &&
                   material.AccessContext.RequireScope() == scope && sourceReferences.AccessContext.RequireScope() == scope;
        }
    }

    private async ValueTask<RuntimeIngressAdmissionReceipt?> FindAcceptedAsyncCore(TriggerScope scope, string sourceOutboxItemId,
        string requestFingerprint, CancellationToken cancellationToken = default)
    {
        Require(scope, cancellationToken); RequireOwnedBoundary();
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceOutboxItemId); ArgumentException.ThrowIfNullOrWhiteSpace(requestFingerprint);
        var row = await LoadAsync(scope.Persistence, sourceOutboxItemId, false, cancellationToken);
        return row is null ? null : RuntimeIngressAdmissionValidation.Replay(Read(row, scope.Persistence, sourceOutboxItemId),
            scope, sourceOutboxItemId, requestFingerprint);
    }

    private async ValueTask<RuntimeIngressAdmissionReceipt> AdmitAsyncCore(RuntimeIngressAdmissionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Require(request.Scope, cancellationToken); RequireOwnedBoundary();
        ArgumentNullException.ThrowIfNull(request.Candidate);
        var source = request.Candidate.StandaloneIngress;
        var replay = await FindAcceptedAsync(request.Scope, source.OutboxItemId, source.RequestFingerprint, cancellationToken);
        if (replay is not null) return replay;
        ArgumentNullException.ThrowIfNull(request.Targets);
        request = request with { Targets = Array.AsReadOnly(request.Targets.ToArray()) };
        RuntimeIngressAdmissionValidation.CheckCandidate(request);
        RequireDeliverable(request.Candidate);
        var material = (EfWorkflowExecutableStore)executables.GetMaterialStore();
        RuntimeIngressAdmissionReceipt? accepted = null;
        try
        {
            await leases.ExecuteFencedAsync(request.Candidate.SubscriptionDelivery.Recipients.Select(recipient => recipient.Material).Distinct().ToArray(),
                "standalone-ingress:" + source.OutboxItemId + ":" + Guid.NewGuid().ToString("N"), async (grants, token) =>
                {
                    await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                    try
                    {
                        var deadlines = await material.FenceRootWriteLeasesAsync(grants, time, token);
                        DateTimeOffset? occurrenceDeadline = null;
                        var existing = await LoadAsync(request.Scope.Persistence, source.OutboxItemId, false, token);
                        if (existing is not null)
                        {
                            accepted = RuntimeIngressAdmissionValidation.Replay(Read(existing, request.Scope.Persistence, source.OutboxItemId),
                                request.Scope, source.OutboxItemId, source.RequestFingerprint);
                            await transaction.RollbackAsync(token);
                            return;
                        }
                        var aggregate = await resources.FindAsync(request.Scope, source.TriggerId, token) ??
                            throw new TriggerOperationException("conflict", "The trigger was removed before admission.");
                        if (!await EfStandaloneTriggerStore.LockResourceAsync(context, request.Scope, source.TriggerId, request.ExpectedTriggerRevision, token))
                            throw new TriggerOperationException("conflict", "The trigger changed before admission.");
                        RuntimeIngressAdmissionValidation.CheckAggregate(request, aggregate);
                        foreach (var target in request.Targets.OrderBy(target => target.DefinitionId, StringComparer.Ordinal).ThenBy(target => target.SlotName, StringComparer.Ordinal))
                            await FenceTargetAsync(request, target, token);
                        foreach (var recipient in request.Candidate.SubscriptionDelivery.Recipients)
                            await FenceRecipientAsync(recipient, token);
                        EnsureLive();
                        if (request.ScheduleClaim is { } occurrence)
                        {
                            StandaloneScheduleAuthority.Validate(occurrence, source);
                            if (schedules is not EfRecurringTriggerScheduleStore recurring || !recurring.Uses(context, request.Scope.Persistence))
                                throw new NotSupportedException("The actual selected EF recurring schedule store is unavailable.");
                            occurrenceDeadline = await recurring.FenceStandaloneOccurrenceAsync(occurrence, time, token);
                        }
                        if (request.Reservation is { } reservation)
                        {
                            RuntimeIngressReservationRules.CheckAdmission(request, reservation);
                            await new EfIngressReservationStore(context, access).FenceAsync(reservation, token);
                        }
                        StageSource(request);
                        await context.SaveChangesAsync(token);
                        EnsureLive();
                        await transaction.CommitAsync(token);
                        accepted = new(request.Candidate, false);

                        void EnsureLive()
                        {
                            token.ThrowIfCancellationRequested();
                            if (source.RecordedAt > time.GetUtcNow() || request.Targets.Any(target =>
                                request.Candidate.SubscriptionDelivery.Recipients.Any(recipient => recipient.SubscriptionId == target.SubscriptionId) &&
                                target.SourceReference?.IsLive(time.GetUtcNow()) != true))
                                throw new InvalidDataException("An accepted publication expired before physical admission committed.");
                            if (occurrenceDeadline is { } scheduleDeadline && scheduleDeadline <= time.GetUtcNow())
                                throw new TriggerOperationException("conflict", "The schedule occurrence expired before source acceptance.");
                            foreach (var deadline in deadlines)
                                if (time.GetUtcNow() >= deadline.ExpiresAt)
                                    throw new Core.Exceptions.WorkflowExecutableRootWriteLeaseLostException(deadline.Grant.ArtifactId, deadline.Grant.LeaseId);
                        }
                    }
                    catch
                    {
                        try { await transaction.RollbackAsync(CancellationToken.None); } catch { }
                        throw;
                    }
                    finally { context.ChangeTracker.Clear(); }
                }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch
        {
            // A simultaneous identical winner remains authoritative even when today's resource/material has since changed.
            context.ChangeTracker.Clear();
            var winner = await FindAcceptedAsync(request.Scope, source.OutboxItemId, source.RequestFingerprint, cancellationToken);
            if (winner is not null) return winner;
            throw;
        }
        return accepted ?? throw new InvalidOperationException("Ingress admission produced no physical acceptance.");
    }

    private async ValueTask FenceTargetAsync(RuntimeIngressAdmissionRequest request, RuntimeIngressTargetObservation target, CancellationToken token)
    {
        var scope = request.Scope.Persistence.Value;
        if (!await EfAdmissionTargetFence.LockSlotAsync(context, scope, target.DefinitionId, target.SlotName, target.Slot, token))
            throw new TriggerOperationException("conflict", "A target slot changed before admission.");
        WorkflowExecutableSourceReference? actualReference = null;
        if (target.Slot?.ActiveActivationId is { } activation)
        {
            // This SERIALIZABLE physical read fences a known absent reference too.
            var sourceReferences = (EfWorkflowExecutableSourceReferenceStore)references;
            actualReference = (await sourceReferences.ReadPhysicalMaintenanceSourceAsync(scope,
                WorkflowActivationReferenceIdentity.Create(activation), token))?.Value;
            if (actualReference is not null && !await EfAdmissionTargetFence.LockSourceAsync(sourceReferences, scope, actualReference, token))
                throw new TriggerOperationException("conflict", "A target source changed before admission.");
        }
        RuntimeIngressAdmissionValidation.CheckTarget(request, target, target.Slot, actualReference, time.GetUtcNow());
    }

    private async ValueTask FenceRecipientAsync(RuntimeSubscriptionRecipient recipient, CancellationToken token)
    {
        var actual = await executables.FindMaterialAsync(recipient.Material.ArtifactId, token) ??
            throw new InvalidDataException("The accepted target material was removed.");
        RuntimeIngressAdmissionValidation.CheckMaterial(recipient, actual);
    }

    private void StageSource(RuntimeIngressAdmissionRequest request)
    {
        var scope = request.Scope.Persistence.Value;
        var row = RuntimePostCommitOutboxRow.ToEntity(request.Candidate, scope,
            RuntimePostCommitOutboxRow.RowId(scope, request.Candidate.OutboxItemId), 1,
            RuntimeSchemaWriteVersion.Outbox(context));
        context.RuntimePostCommitOutbox.Add(row);
    }

    public ValueTask<RuntimePostCommitOutboxItem> ReadSourceAsync(RuntimeDeliverySourceContext source, CancellationToken cancellationToken = default) =>
        MutateAsync(source, item => item, cancellationToken);

    public ValueTask<RuntimePostCommitOutboxItem> RecordRecipientFailureAsync(RuntimeDeliverySourceContext source, string recipientId,
        RuntimeRecipientRecoveryState recoveryState, string code, DateTimeOffset? retryAt, CancellationToken cancellationToken = default) =>
        MutateAsync(source, item => RuntimeIngressAdmissionValidation.RecordFailure(item, recipientId, recoveryState, code, retryAt), cancellationToken);

    private async ValueTask<RuntimeCommittedRecipient> ReadCommittedRecipientAsyncCore(RuntimeCommittedRecipientAuthority authority,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(authority);
        RequireScope(authority.Scope, cancellationToken); RequireOwnedBoundary();
        var row = await LoadAsync(authority.Scope, authority.SourceOutboxItemId, false, cancellationToken) ??
            throw new InvalidDataException("The actual accepted ingress source does not exist.");
        var item = Read(row, authority.Scope, authority.SourceOutboxItemId);
        return RuntimeIngressAdmissionValidation.Committed(item, authority);
    }

    private ValueTask<RuntimePostCommitOutboxItem> MutateAsync(RuntimeDeliverySourceContext source,
        Func<RuntimePostCommitOutboxItem, RuntimePostCommitOutboxItem> mutate, CancellationToken cancellationToken) =>
        EfTriggerBoundary.RunAsync(() => MutateCore(source, mutate, cancellationToken), source?.Scope.Value, source?.SourceOutboxItemId);

    private ValueTask<RuntimePostCommitOutboxItem> MutateCore(RuntimeDeliverySourceContext source,
        Func<RuntimePostCommitOutboxItem, RuntimePostCommitOutboxItem> mutate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        RequireScope(source.Scope, cancellationToken); RequireOwnedBoundary();
        return ChangeAsync(source.Scope, source.SourceOutboxItemId, item =>
        {
            RuntimeIngressAdmissionValidation.CheckClaim(item, source, time.GetUtcNow());
            return mutate(item);
        }, cancellationToken, source);
    }

    private ValueTask<RuntimePostCommitOutboxItem> ChangeAsync(PersistenceScope scope, string id,
        Func<RuntimePostCommitOutboxItem, RuntimePostCommitOutboxItem> mutate, CancellationToken cancellationToken,
        RuntimeDeliverySourceContext? claim = null) => ChangeObservedAsync(scope, id, (item, _) => ValueTask.FromResult(mutate(item)), cancellationToken, claim);

    private async ValueTask<RuntimePostCommitOutboxItem> ChangeObservedAsync(PersistenceScope scope, string id,
        Func<RuntimePostCommitOutboxItem, CancellationToken, ValueTask<RuntimePostCommitOutboxItem>> mutate, CancellationToken cancellationToken,
        RuntimeDeliverySourceContext? claim = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                var row = await LoadAsync(scope, id, true, cancellationToken) ?? throw new InvalidDataException("The actual accepted ingress source does not exist.");
                var current = Read(row, scope, id);
                var replacement = await mutate(current, cancellationToken);
                if (claim is not null) RuntimeIngressAdmissionValidation.CheckClaim(replacement, claim, time.GetUtcNow());
                if (!ReferenceEquals(current, replacement))
                {
                    RuntimePostCommitOutboxRow.Copy(row, replacement, scope.Value, checked(row.Revision + 1),
                        RuntimeSchemaWriteVersion.Outbox(context));
                    await context.SaveChangesAsync(cancellationToken);
                }
                if (claim is not null) RuntimeIngressAdmissionValidation.CheckClaim(replacement, claim, time.GetUtcNow());
                await transaction.CommitAsync(cancellationToken);
                return replacement;
            }
            catch (Exception exception) when (attempt < 3 && EfRelationalExceptionClassifier.IsSaveConflict(exception,
                EfWriteConflict.Concurrency | EfWriteConflict.Transient))
            { await context.RollbackAndClearAsync(transaction); }
            finally { context.ChangeTracker.Clear(); }
        }
    }

    private Task<RuntimePostCommitOutboxEntity?> LoadAsync(PersistenceScope scope, string sourceId, bool tracking, CancellationToken token)
    {
        var id = RuntimePostCommitOutboxRow.RowId(scope.Value, sourceId);
        var query = context.RuntimePostCommitOutbox.Where(row => row.Id == id);
        return tracking ? query.SingleOrDefaultAsync(token) : query.AsNoTracking().SingleOrDefaultAsync(token);
    }

    private static RuntimePostCommitOutboxItem Read(RuntimePostCommitOutboxEntity row, PersistenceScope scope, string id) =>
        RuntimePostCommitOutboxRow.ReadChecked(row, scope.Value, id);

    /// <summary>Accepts only what the engine can start, and a request that waiting workflows may want only from a source that hands it to them.</summary>
    private void RequireDeliverable(RuntimePostCommitOutboxItem candidate)
    {
        var source = candidate.StandaloneIngress;
        if (candidate.SubscriptionDelivery.WaitCandidate is not null && !recipients!.SelectsDetachedWaits(source) ||
            candidate.SubscriptionDelivery.Recipients.Any(recipient => !recipients!.CanAdmit(source, recipient)))
            throw new NotSupportedException("The engine of this host cannot deliver this request.");
    }

    private void RequireOwnedBoundary()
    {
        if (context.ChangeTracker.HasChanges() || context.Database.CurrentTransaction is not null || context.Database.GetEnlistedTransaction() is not null ||
            System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException("Checked ingress requires a clean Runtime context and its own transaction.");
    }

    private void Require(TriggerScope scope, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        RequireScope(scope.Persistence, token);
        RuntimeIngressAdmissionValidation.CheckScope(access, scope);
    }

    private void RequireScope(PersistenceScope scope, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!SupportsAdmission) throw new NotSupportedException("Standalone ingress requires one coherent EF resource, outbox, publication and retention family.");
        access.Current.RequireScope(); access.Current.EnsureScope(scope);
    }
}
