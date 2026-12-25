using System.Security.Cryptography;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.Foundation.Hosting.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    private RootIssuer? _atomicStartIssuer;

    internal async Task<Contract.Admission?> AdmitAtomicRootStartAsync(string tenant, string operation, StartSpec spec,
        ProtectAndAdmitRootStartAsync protectAndCommit,
        CancellationToken token, CancellationToken caller)
    {
        FoundationRootCreator.RequireCreator(operation, spec);
        var issuer = Volatile.Read(ref _atomicStartIssuer) ?? await ReadAtomicStartIssuerAsync(token);
        var storedOperation = ProtectedStartRules.OneWayOperation(operation);
        var digest = ProtectedStartRules.OneWayOperationDigest(operation);
        var name = tenant + "_" + Guid.NewGuid().ToString("N");
        var preferred = InstanceRef.Spread(name, issuer.PartitionCount);
        using var attempt = pressure?.Begin(tenant, RootAdmissionKind.Start);
        var actor = InstanceRef.In(attempt?.Place(preferred, issuer.PartitionCount) ?? preferred, name);
        try { attempt?.Require(actor.Partition); }
        catch (RootAdmissionRefused)
        {
            var duplicate = await ReadDuplicateAsync();
            if (duplicate is null) throw;
            return duplicate;
        }
        var reference = FoundationRootCreator.ReferenceFor(issuer.Key, tenant, new(actor.Id, 1));
        var creator = FoundationRootCreator.Create(actor, storedOperation, digest, spec, null, null);
        var fingerprint = CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload)!;
        var (header, payload) = EncodeCreator(creator);
        if (!FitsEnvelope(header, payload, null))
            return await ReadDuplicateAsync() ?? throw new MetadataLimitExceeded(nameof(spec), EfStore.RootContentBytes);
        // Proof of retirement uses the same signed birth identity. A pin, when the start writes one (its activation's
        // protection row is not open, #6350), becomes visible with the birth, so cleanup never observes an orphan pin.
        // The deadline is part of that signed identity only. This path writes no preparation row, so nothing
        // enforces it: the caller's budget bounds the attempt instead.
        var stage = new PreparedRootStart(tenant, reference, actor.Id, actor.Partition, digest, fingerprint,
            PreparedStartRules.OneWayDeadline(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        var offer = PreparedStartRules.Offer(stage, spec, issuer.Key);
        var window = (long)ReceiptWindow(deduplicationWindow, null).TotalMilliseconds;
        string? winner = null;
        RootAdmissionRefused? refusal = null;
        bool accepted;
        try { accepted = await protectAndCommit(offer, WriteCreatorAsync, token, caller); }
        catch (TimeoutException)
        {
            // The protector could not tell whether an attempt committed. A published start whose activation
            // protects its executable leaves no pin to read back (#6350); the receipt is the readback: this
            // attempt's own reference names an actor no other attempt can create.
            if (await ReadReceiptAsync(liveOnly: false, caller) != reference) throw;
            accepted = true;
        }
        // A retry whose earlier attempt committed finds its own receipt.
        if (accepted || winner == reference)
        {
            attempt?.Committed();
            wake?.Send([actor.Partition]);
            return new(Contract.AdmissionOutcome.Accepted, new(reference));
        }
        if (winner is not null) return new(Contract.AdmissionOutcome.Duplicate, new(winner));
        if (refusal is not null) return refusal.Admission;
        if (await ReadDuplicateAsync() is { } duplicateAfterProtection) return duplicateAfterProtection;
        throw new RootAdmissionRefused(Contract.RefusalReason.TargetMismatch, TimeSpan.Zero);

        async Task<Contract.Admission?> ReadDuplicateAsync() =>
            await ReadReceiptAsync(liveOnly: true, token) is { } existing ? new(Contract.AdmissionOutcome.Duplicate, new(existing)) : null;

        // The readback of an unknown outcome uses the caller's token: the attempt's budget has run out by then.
        async Task<string?> ReadReceiptAsync(bool liveOnly, CancellationToken ct)
        {
            await using var db = create();
            await using var read = await db.Database.BeginTransactionAsync(ct);
            var statements = RootAdmissionStatements.For(db);
            await statements.LockFormatAsync(db, ct);
            return await statements.ReadStartReceiptAsync(db, tenant, digest, liveOnly, ct);
        }

        async ValueTask<bool> WriteCreatorAsync(SharedStoreTransaction shared, CancellationToken ct)
        {
            var transaction = SharedTransactions.Open(shared);
            (winner, refusal) = (null, null);
            await using var db = create();
            var statements = RootAdmissionStatements.For(db);
            db.Database.SetDbConnection(transaction.Connection ?? throw new InvalidOperationException("Missing shared PostgreSQL connection."));
            await using var joined = await db.Database.UseTransactionAsync(transaction, ct);
            var current = await statements.LockFormatAndReadIssuerAsync(db, ct);
            if (current.PartitionCount != issuer.PartitionCount || !CryptographicOperations.FixedTimeEquals(current.Key, issuer.Key))
            {
                // Fail this start and read the store again for the next one: a reinstalled store has a new issuer.
                Interlocked.CompareExchange(ref _atomicStartIssuer, null, issuer);
                throw new StoreFormatException("The shared PostgreSQL connection did not resolve the selected root store.");
            }
            try
            {
                winner = await ExclusiveStarts.CreateAsync(db, tenant, spec, reference,
                    stop => statements.ReadStartReceiptAsync(db, tenant, digest, liveOnly: true, stop), stop => WriteAsync(statements, db, stop), ct);
            }
            catch (RootAdmissionRefused refused) { refusal = refused; }
            return winner is null && refusal is null; // Rolling back also discards the unused pin.
        }

        async Task<string?> WriteAsync(RootAdmissionStatements statements, KernelDb db, CancellationToken ct)
        {
            var write = await statements.WriteStartAsync(db, new(tenant, digest, reference, window,
                creator, fingerprint, header, payload, null), ct);
            if (write.Enqueued) return null;
            if (write.Claimed) throw new StoreFormatException("The shared transaction must write its accepted creator.");
            return await statements.ReadStartReceiptAsync(db, tenant, digest, liveOnly: false, ct) ??
                throw new InvalidOperationException("The conflicting root receipt no longer exists.");
        }
    }

    private async Task<RootIssuer> ReadAtomicStartIssuerAsync(CancellationToken token)
    {
        await using var db = create();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var issuer = await RootAdmissionStatements.For(db).LockFormatAndReadIssuerAsync(db, token);
        return Interlocked.CompareExchange(ref _atomicStartIssuer, issuer, null) ?? issuer;
    }
}
