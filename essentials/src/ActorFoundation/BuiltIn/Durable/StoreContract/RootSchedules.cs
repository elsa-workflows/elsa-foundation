using Kernel.Durable;
using Kernel.Runtime;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Foundation.Hosting;

/// <summary>
/// The rules of managed schedules: which control applies, and which workflow an accepted occurrence starts. They are the same for
/// every <see cref="IRootScheduleStore"/>.
/// </summary>
internal sealed class RootSchedules(IRootScheduleStore store, string scheduleActorType, RootAdmissionPressure? pressure = null)
    : Contract.IScheduleRootControls
{
    private static readonly TimeSpan ControlReceiptRetention = TimeSpan.FromHours(1);
    private readonly string _actorType = RequireActorType(scheduleActorType);

    internal static string RequireActorType(string? configuredActorType)
    {
        if (string.IsNullOrWhiteSpace(configuredActorType) || !FoundationMetadataLimits.FitsName(configuredActorType))
            throw new NotSupportedException("Schedule roots require a host-bound actor type.");
        return configuredActorType;
    }

    /// <summary>Checks that the store can be read as one that keeps schedules.</summary>
    internal Task VerifyAsync(CancellationToken token) => store.ReadAsync((_, _) => Task.FromResult(true), token);

    internal Contract.IScheduleOccurrenceAdmissions BindOccurrences(Contract.BoundScope scope, string workflowType) =>
        new OccurrenceAdmissions(this, scope, workflowType);

    public ValueTask<Contract.ScheduleControlResult> ApplyScheduleControlAsync(Contract.BoundScope scope, string definition,
        string scheduleKey, long revision, Contract.ScheduleControlKind kind, string? setHeader = null, CancellationToken cancellationToken = default) =>
        ApplyAsync(scope, ScheduleControlIntent.Managed(definition, scheduleKey, revision, kind, setHeader), cancellationToken);

    public ValueTask<Contract.ScheduleControlResult> ApplyRecurringEventControlAsync(Contract.BoundScope scope, string eventKey,
        long revision, Contract.ScheduleControlKind kind, string? setHeader = null, CancellationToken cancellationToken = default) =>
        ApplyAsync(scope, ScheduleControlIntent.RecurringEvent(eventKey, revision, kind, setHeader), cancellationToken);

    private async ValueTask<Contract.ScheduleControlResult> ApplyAsync(Contract.BoundScope scope, ScheduleControlIntent intent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var tenant = scope.Tenant;
        intent.Validate();
        return await store.WriteAsync<Contract.ScheduleControlResult>(async (transaction, token) =>
        {
            await transaction.RequireOwnerAsync(_actorType, token);
            await transaction.LockControlAsync(tenant, intent.Key.Key, token);
            var root = await FindRootAsync(transaction, tenant, intent.Key, token);
            var current = await transaction.ReadControlAsync(tenant, intent.Key.Key, token);
            var next = intent.Mark(tenant, _actorType, root?.Reference);
            if (Compare(current, next) is { } outcome) return Result(outcome, current!.Reference);

            if (root is not null)
                await transaction.EnqueueControlAsync(root, intent.Encode(tenant, _actorType, root.Reference), ControlReceiptRetention, token);
            else if (intent.Kind == Contract.ScheduleControlKind.Set)
            {
                var start = new StartSpec(_actorType, intent.SetHeader!, History: History.Minimal);
                FoundationRootCreator.RequireCreator(intent.Key.CreatorOperation, start);
                var created = RootCreation.ForSchedule(tenant, intent.Key, start, await transaction.ReadIssuerAsync(token));
                if (!await transaction.TryCreateRootAsync(tenant, intent.Key, _actorType, created, token))
                    throw new StoreFormatException("The locked schedule control could not create its schedule root.");
                next = next with { Reference = created.Reference };
            }

            if (!await transaction.TryWriteControlAsync(next, current, token))
                throw new StoreFormatException("The schedule control changed before its atomic write.");
            return Result(Contract.ScheduleControlOutcome.Applied, next.Reference);
        }, cancellationToken);

        static Contract.ScheduleControlResult Result(Contract.ScheduleControlOutcome outcome, string? reference) =>
            new(outcome, reference is null ? null : new Contract.ActorRef(reference));
    }

    /// <summary>Null when <paramref name="next"/> applies, or else why it does not.</summary>
    private static Contract.ScheduleControlOutcome? Compare(ScheduleControlMark? current, ScheduleControlMark next)
    {
        if (current is null)
            return next.Reference is null ? null : throw new StoreFormatException("The schedule root has no control watermark.");
        if (current.Tenant != next.Tenant || current.Key != next.Key || current.Definition != next.Definition ||
            current.ActorType != next.ActorType || current.Revision <= 0 || current.Kind is not ("set" or "stop") ||
            current.Reference != next.Reference || current.Kind == "set" && current.Reference is null ||
            !FoundationRootCreator.IsGeneratedReference(current.Fingerprint))
            throw new StoreFormatException("The schedule control watermark differs from its scoped identity.");
        if (current.Revision > next.Revision) return Contract.ScheduleControlOutcome.Stale;
        if (current.Revision < next.Revision) return null;
        return current.Kind == next.Kind && current.Fingerprint == next.Fingerprint
            ? Contract.ScheduleControlOutcome.Duplicate : Contract.ScheduleControlOutcome.Conflict;
    }

    private async Task<Contract.Admission> AdmitOccurrenceAsync(string tenant, RootScheduleOccurrence occurrence, StartSpec workflow,
        CancellationToken cancellationToken)
    {
        occurrence.Validate();
        FoundationRootCreator.RequireCreator(occurrence.CreatorOperation, workflow);
        using var attempt = pressure?.Begin(tenant, RootAdmissionKind.Start);
        // A busy attempt can only find an earlier admission, so it does not wait for the right to write.
        var admission = attempt?.IsBusy == true
            ? await store.ReadAsync(AdmitAsync, cancellationToken)
            : await store.WriteAsync(AdmitAsync, cancellationToken);
        if (admission.Outcome == Contract.AdmissionOutcome.Accepted) attempt?.Committed();
        return admission;

        async Task<Contract.Admission> AdmitAsync(IRootScheduleTransaction transaction, CancellationToken token)
        {
            await transaction.RequireOwnerAsync(_actorType, token);
            if ((await FindRootAsync(transaction, tenant, occurrence.Schedule, token))?.Reference != occurrence.ScheduleReference)
                return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.TargetMismatch);

            var creation = RootCreation.ForOccurrence(tenant, occurrence, workflow, await transaction.ReadIssuerAsync(token));
            var reference = new Contract.ActorRef(creation.Reference);
            if (await FindBirthAsync(transaction, tenant, creation, false, token) is not null)
                return new(Contract.AdmissionOutcome.Duplicate, reference);

            try { attempt?.Require(creation.Creator.Target.Partition); }
            catch (RootAdmissionRefused)
            {
                // Another caller may have committed the same occurrence since the read above.
                if (await FindBirthAsync(transaction, tenant, creation, false, token) is null) throw;
                return new(Contract.AdmissionOutcome.Duplicate, reference);
            }
            if (await transaction.TryCreateWorkflowAsync(tenant, creation, token))
                return new(Contract.AdmissionOutcome.Accepted, reference);
            if (await FindBirthAsync(transaction, tenant, creation, false, token) is null)
                throw new StoreFormatException("A concurrent scheduled start has no committed birth.");
            return new(Contract.AdmissionOutcome.Duplicate, reference);
        }
    }

    /// <summary>Whether <paramref name="job"/> belongs to the actor of <paramref name="schedule"/>, known outside as <paramref name="reference"/>.</summary>
    internal Task<bool> OwnsJobAsync(WorkerJobIdentity job, string reference, JobSchedule schedule, CancellationToken cancellationToken) =>
        store.ReadAsync(async (transaction, token) =>
        {
            if (await transaction.FindRootAsync(job.Tenant, schedule.Key, token) is not { } root || root.Definition != schedule.Definition ||
                root.ActorType != _actorType || root.BirthActor != job.Actor || root.BirthPartition != job.Partition)
                return false;
            RequireIdentity(root, job.Tenant, new(schedule.Definition, schedule.Key));
            return root.Reference == reference;
        }, cancellationToken);

    private Task<bool> IsRetiredAsync(string tenant, RootScheduleOccurrence occurrence, StartSpec workflow, string reference,
        CancellationToken cancellationToken)
    {
        occurrence.Validate();
        FoundationRootCreator.RequireCreator(occurrence.CreatorOperation, workflow);
        return store.ReadAsync(async (transaction, token) =>
        {
            if ((await FindRootAsync(transaction, tenant, occurrence.Schedule, token))?.Reference != occurrence.ScheduleReference)
                return false;
            var creation = RootCreation.ForOccurrence(tenant, occurrence, workflow, await transaction.ReadIssuerAsync(token));
            // Only a birth that was acknowledged is asked about here, so one without rows was deleted.
            return creation.Reference == reference &&
                await FindBirthAsync(transaction, tenant, creation, true, token) is null or { Retired: true };
        }, cancellationToken);
    }

    private async Task<StoredScheduleRoot?> FindRootAsync(IRootScheduleTransaction transaction, string tenant, ScheduleRootKey key,
        CancellationToken token)
    {
        if (await transaction.FindRootAsync(tenant, key.Key, token) is not { } root) return null;
        RequireIdentity(root, tenant, key);
        return root;
    }

    private void RequireIdentity(StoredScheduleRoot root, string tenant, ScheduleRootKey key)
    {
        if (root.Key != key.Key || root.Definition != key.Definition || root.ActorType != _actorType || root.BirthTenant != tenant ||
            !FoundationRootCreator.IsGeneratedReference(root.Reference) || root.BirthCreation != 1 ||
            root.BirthPartition is not { } partition || root.BirthActor is not { } actor || root.BirthCreator != "root:" + actor ||
            !IsScheduleActor(tenant, actor, partition))
            throw new StoreFormatException("A schedule root differs from its exact inventory identity.");
    }

    private static bool IsScheduleActor(string tenant, string actor, int partition)
    {
        var prefix = InstanceRef.In(partition, ScheduleRootKey.NamePrefix(tenant)).Id;
        return actor.StartsWith(prefix, StringComparison.Ordinal) && Guid.TryParseExact(actor.AsSpan(prefix.Length), "N", out _);
    }

    // The birth outlives the workflow by a week, so an occurrence that is delivered again in that time is not started again.
    private static async Task<StoredWorkflowBirth?> FindBirthAsync(IRootScheduleTransaction transaction, string tenant, RootCreation expected,
        bool confirmRetirement, CancellationToken token)
    {
        if (await transaction.FindBirthAsync(expected.Reference, confirmRetirement, token) is not { } birth) return null;
        var creator = expected.Creator;
        if (birth.Tenant != tenant || birth.Actor != creator.Target.Id || birth.Partition != creator.Target.Partition || birth.Creation != 1 ||
            birth.Creator != creator.InboxKey.Id || birth.Fingerprint != expected.Fingerprint)
            throw new StoreFormatException("The scheduled workflow birth differs from its accepted occurrence.");
        if (!birth.HasLineage) throw new StoreFormatException("The scheduled workflow birth has no exact lineage receipt.");
        return birth;
    }

    private sealed class OccurrenceAdmissions(RootSchedules schedules, Contract.BoundScope scope, string workflowType)
        : Contract.IScheduleOccurrenceAdmissions
    {
        public async ValueTask<Contract.Admission> AdmitAsync(Contract.AcceptedScheduleOccurrence occurrence, Contract.StartSpec workflow,
            CancellationToken cancellationToken = default)
        {
            try
            {
                return await schedules.AdmitOccurrenceAsync(scope.Tenant, RootScheduleOccurrence.FromContract(occurrence),
                    RootScheduleOccurrence.WorkflowStart(workflow, workflowType), cancellationToken);
            }
            catch (RootAdmissionRefused refusal) { return refusal.Admission; }
        }

        public ValueTask<bool> ConfirmRetiredAsync(Contract.AcceptedScheduleOccurrence occurrence, Contract.StartSpec workflow,
            Contract.ActorRef actor, CancellationToken cancellationToken = default) =>
            new(schedules.IsRetiredAsync(scope.Tenant, RootScheduleOccurrence.FromContract(occurrence),
                RootScheduleOccurrence.WorkflowStart(workflow, workflowType), actor.Id, cancellationToken));
    }
}
