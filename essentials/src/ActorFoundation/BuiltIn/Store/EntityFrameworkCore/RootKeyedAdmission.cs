using Kernel.Runtime;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.Foundation.Hosting.RootAdmissionWire;

namespace Kernel.EntityFramework;

/// <summary>Exact binary key bindings and receipts for each logical creation of a caller-key root.</summary>
internal static class RootKeyedAdmission
{
    internal sealed record Request(string Tenant, string Key, string Operation, string Kind, string? Payload,
        StartSpec? Start, long? Due, long Window);

    internal sealed record Life(InstanceRef Address, long Generation, string Reference);

    internal static Request? Prepare(string tenant, Contract.Target.Key target, string id, string kind, string? payload, long? due,
        long window, string? actorType)
    {
        StartSpec? start = null;
        if (target.Spec is { } publicStart)
        {
            if (publicStart.Type != actorType || publicStart.Ephemeral || !StartLabels.TryEncode(publicStart.Labels, out var labels)) return null;
            start = new(publicStart.Type, publicStart.TypeData, publicStart.Input, History: (History)publicStart.History, Labels: labels);
        }
        if (string.IsNullOrEmpty(target.CallerKey) || string.IsNullOrEmpty(id) ||
            !FoundationKeyAdmission.FitsRequest(target.CallerKey, id, kind, payload, start) ||
            start is null && !FoundationMetadataLimits.IsOrdinaryKind(kind))
            return null;
        return new(tenant, target.CallerKey, id, kind, payload, start, due, window);
    }

    internal static async Task<Contract.Admission?> ApplyAsync(KernelDb db, Request request, byte[] issuer, int partitions,
        HeldRootRequest? caller, Func<Life, CancellationToken, Task<bool>> canReceive,
        RootAdmissionPressure.Attempt? attempt, CancellationToken token)
    {
        var statements = RootKeyedStatements.For(db);
        var keyBytes = DurableKeyJson.CodeUnits(request.Key);
        var keyDigest = FoundationRootCreator.OperationDigest(request.Key);
        var binding = await statements.ReadBindingAsync(db, request.Tenant, keyDigest, token);

        // Keep stable logical identity and placement. Each life has its own ordinary physical root, so the
        // checkpoint, inbox, journal, child bindings and replies cannot resolve through a reused physical address.
        var qualified = FoundationKeyAdmission.QualifiedName(request.Tenant, request.Key);
        var partition = InstanceRef.Spread(qualified, partitions);
        var logicalActor = InstanceRef.In(partition, request.Tenant + "_key/" + keyDigest);
        FoundationKeyAdmission.Binding? bound = null;
        Life? current = null;
        if (binding is not null)
        {
            if (!binding.KeyBytes.AsSpan().SequenceEqual(keyBytes) || binding.Actor != logicalActor.Id || binding.Partition != partition ||
                binding.Generation <= 0)
                throw new StoreFormatException("The exact caller key differs from its persisted root binding.");
            current = LifeFor(binding.Generation);
            if (binding.Reference != current.Reference)
                throw new StoreFormatException("The caller-key binding does not name the exact life at its generation.");
            bound = new(logicalActor, current.Generation, current.Reference, binding.ReuseAfter);
        }
        else if (request.Start is null)
            return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.TargetMismatch);

        var operation = FoundationRootCreator.OperationDigest(request.Operation);
        var wire = new KeyRequest(logicalActor.Id, request.Operation, request.Kind, request.Start?.Input ?? request.Payload,
            request.Start, request.Window, request.Due);
        var fingerprint = wire.Digest;
        var previous = await statements.ReadReceiptAsync(db, logicalActor.Id, operation, token);
        if (previous is not null)
        {
            if (current is null || previous.Generation <= 0 ||
                previous.Generation > current.Generation || LifeFor(previous.Generation).Reference != previous.Reference)
                throw new StoreFormatException("The caller operation receipt names another life.");
            return previous.Fingerprint == fingerprint
                ? new(Contract.AdmissionOutcome.Duplicate, new Contract.ActorRef(previous.Reference))
                : new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.Conflict);
        }

        // Consult the exact life while still holding the binding before reading the clock for a new write.
        if (request.Start is null && (current is null || !await canReceive(current, token)))
            return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.TargetMismatch);
        FoundationKeyAdmission.Head? head = request.Start is not null && current is not null ? await ReadPredecessorAsync(current) : null;

        var now = await statements.ReadClockAsync(db, token);
        if (caller is not null && (!caller.IsOpen || caller.Caller.Deadline <= now)) return null;
        var replyTo = caller?.Address;
        var until = checked(now + request.Window);
        Life life;
        if (request.Start is { } spec)
        {
            var plan = FoundationKeyAdmission.PlanStart(bound, head, now, request.Window, operation);
            if (plan.Creation is not { } next)
                return plan.Outcome == FoundationKeyAdmission.Outcome.ObligationOutstanding
                    ? new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.ObligationOutstanding, RetryAfter: TimeSpan.FromSeconds(1))
                    : new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.Repeat);
            life = LifeFor(next.Generation);
            var creator = FoundationRootCreator.Create(life.Address, wire.WireId, FoundationRootCreator.OperationDigest(wire.WireId),
                spec, request.Due, replyTo);
            var (header, body) = EncodeCreator(creator);
            if (!FitsEnvelope(header, body, replyTo)) return new(Contract.AdmissionOutcome.Refused);
            attempt?.Require(partition);
            var birth = CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload);
            RequireWritten(await statements.InsertBirthAsync(db, request.Tenant, life, partition, creator.InboxKey.Id, birth,
                StartLabels.Executable(creator.Start), token) == 1);
            if (current is null)
                RequireWritten(await statements.InsertBindingAsync(db, request.Tenant, keyDigest, keyBytes, logicalActor.Id, partition, life,
                    plan.ReuseAfter, token) == 1);
            else
                RequireWritten(await statements.AdvanceBindingAsync(db, request.Tenant, keyDigest, logicalActor.Id, current, life,
                    plan.ReuseAfter, token) == 1);
            await EnqueueAsync(creator.InboxKey.Id, 0, creator.Kind, header, body, keepUntil: null);
        }
        else
        {
            life = current!;
            var (header, body, kind) = EncodeDirect(wire.WireId, 1, request.Kind, request.Payload, request.Due,
                held: replyTo is not null, keyed: true);
            if (!FitsEnvelope(header, body, replyTo)) return new(Contract.AdmissionOutcome.Refused);
            attempt?.Require(partition);
            var occurrence = $"{life.Reference}/{FoundationRootCreator.OperationDigest(wire.WireId)}/{Guid.NewGuid():N}";
            await EnqueueAsync(occurrence, InboxKey.FoundationOccurrenceScope, kind, header, body, until);
        }
        RequireWritten(await statements.InsertReceiptAsync(db, logicalActor.Id, operation, fingerprint, life, token) == 1);
        return new(Contract.AdmissionOutcome.Accepted, new Contract.ActorRef(life.Reference));

        Life LifeFor(long generation)
        {
            var address = generation == 1 ? logicalActor :
                new InstanceRef(FormattableString.Invariant($"{logicalActor.Id}/life-{generation}"));
            return new(address, generation, FoundationRootCreator.ReferenceFor(issuer, request.Tenant, new(address.Id, 1)));
        }

        async Task<FoundationKeyAdmission.Head> ReadPredecessorAsync(Life prior)
        {
            var row = await statements.ReadPredecessorAsync(db, request.Tenant, prior, partition, token);
            return new(prior.Generation, row.Retired, row.HasCascadeObligation);
        }

        Task EnqueueAsync(string id, long scope, string kind, string header, string? payload, long? keepUntil)
        {
            db.InboxWrites.Add(partition);
            return statements.EnqueueAsync(db, life.Address.Id, partition, id, scope, kind, header, payload, request.Due, keepUntil,
                replyTo, token);
        }
    }

    internal static void RequireWritten(bool written)
    {
        if (!written) throw new StoreFormatException("The caller-key rows changed under the key lock.");
    }
}
