using System.Security.Cryptography;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class RootAdmission
{
    private RootIssuer? _atomicStartIssuer;

    /// <summary>Admits a start in the transaction in which the host protects its executable. Both use the same database.</summary>
    internal async Task<Contract.Admission?> AdmitAtomicRootStartAsync(string tenant, string operation, StartSpec spec,
        ProtectAndAdmitRootStartAsync protectAndCommit, CancellationToken token, CancellationToken caller)
    {
        FoundationRootCreator.RequireCreator(operation, spec);
        var issuer = Volatile.Read(ref _atomicStartIssuer) ?? await ReadAtomicStartIssuerAsync(token);
        var start = new RootStart(tenant, ProtectedStartRules.OneWayOperation(operation), spec);
        var digest = FoundationRootCreator.OperationDigest(start.Operation);
        using var attempt = pressure?.BeginStart(tenant);
        string? started;
        RootCreation? root;
        try { (started, root) = await RootStartAdmission.PlaceAsync(start, issuer, attempt, FindStartedAsync, token); }
        catch (MetadataLimitExceeded)
        {
            if (await FindStartedAsync(token) is not { } earlier) throw;
            return Duplicate(earlier);
        }
        if (root is null) return Duplicate(started!);

        var actor = root.Creator.Target;
        // Proof of retirement uses the same signed birth identity. A pin, when the start writes one (its activation's
        // protection row is not open, #6350), becomes visible with the birth, so cleanup never observes an orphan pin.
        // The deadline is part of that signed identity only. This path writes no preparation row, so nothing
        // enforces it: the caller's budget bounds the attempt instead.
        var stage = new PreparedRootStart(tenant, root.Reference, actor.Id, actor.Partition, digest, root.Fingerprint,
            PreparedStartRules.OneWayDeadline(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        RootAdmissionRefused? refusal = null;
        bool accepted;
        try { accepted = await protectAndCommit(PreparedStartRules.Offer(stage, spec, issuer.Key), CreateAsync, token, caller); }
        catch (TimeoutException)
        {
            // The protector could not tell whether an attempt committed. The receipt tells: this attempt's own reference names an actor
            // that no other attempt can create. The budget of the attempt has run out by now, so the caller bounds the read.
            if (await FindStartedAsync(caller) != root.Reference) throw;
            accepted = true;
        }
        if (!accepted && refusal is null) started ??= await FindStartedAsync(token);
        // A retry whose earlier attempt committed finds its own receipt.
        if (accepted || started == root.Reference)
        {
            attempt?.Committed();
            wake?.Send([actor.Partition]);
            return new(Contract.AdmissionOutcome.Accepted, new(root.Reference));
        }
        if (refusal is not null) return refusal.Admission;
        if (started is not null) return Duplicate(started);
        throw new RootAdmissionRefused(Contract.RefusalReason.TargetMismatch, TimeSpan.Zero);

        Task<string?> FindStartedAsync(CancellationToken ct) =>
            _store.RunAsync((store, stop) => new AdmissionStore.StartTransaction(store).FindStartedAsync(tenant, digest, stop), ct, readOnly: true);

        // False makes the host roll back, which also discards the unused pin.
        async ValueTask<bool> CreateAsync(SharedStoreTransaction shared, CancellationToken ct)
        {
            (started, refusal) = (null, null);
            await using var store = await StoreTransaction.JoinAsync(create, SharedTransactions.Open(shared), ct);
            if (store.Issuer.PartitionCount != issuer.PartitionCount || !CryptographicOperations.FixedTimeEquals(store.Issuer.Key, issuer.Key))
            {
                // Fail this start and read the store again for the next one: a reinstalled store has a new issuer.
                Interlocked.CompareExchange(ref _atomicStartIssuer, null, issuer);
                throw new StoreFormatException("The shared transaction does not belong to the engine's store.");
            }
            try
            {
                started = await new AdmissionStore.StartTransaction(store).TryCreateRootAsync(tenant, digest, root,
                    RootAdmissionWire.ReceiptWindow(deduplicationWindow, null), ct);
                return started is null;
            }
            catch (RootAdmissionRefused refused) { refusal = refused; }
            // Another transaction started the same operation in the meantime.
            catch (DbUpdateException error) when (EfRelationalExceptionClassifier.IsUniqueConstraintViolation(error)) { }
            return false;
        }

        static Contract.Admission Duplicate(string reference) => new(Contract.AdmissionOutcome.Duplicate, new ActorCore.ActorRef(reference));
    }

    private async Task<RootIssuer> ReadAtomicStartIssuerAsync(CancellationToken token)
    {
        var issuer = await _store.RunAsync((store, _) => Task.FromResult(store.Issuer), token, readOnly: true);
        return Interlocked.CompareExchange(ref _atomicStartIssuer, issuer, null) ?? issuer;
    }
}
