using System.Security.Cryptography;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    private RootSource? _atomicStartSource;

    internal async Task<Contract.Admission?> AdmitAtomicRootStartAsync(string tenant, string operation, StartSpec spec,
        ProtectAndAdmitRootStartAsync protectAndCommit,
        CancellationToken token, CancellationToken caller, Action<InstanceRef>? wake = null)
    {
        FoundationRootCreator.RequireCreator(operation, spec);
        var prepared = Volatile.Read(ref _atomicStartSource) ?? await ReadAtomicStartSourceAsync(token);
        var issuer = prepared.Issuer ?? throw new StoreFormatException(RootIssuerMissing);
        var storedOperation = ProtectedStartRules.OneWayOperation(operation);
        var digest = ProtectedStartRules.OneWayOperationDigest(operation);
        var name = tenant + "_" + Guid.NewGuid().ToString("N");
        var preferred = InstanceRef.Spread(name, issuer.Partitions);
        using var attempt = pressure?.Begin(tenant, RootAdmissionKind.Start);
        var actor = InstanceRef.In(attempt?.Place(preferred, issuer.Partitions) ?? preferred, name);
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
            RootPreparedStarts.OneWayDeadline(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        var offer = RootPreparedStarts.Offer(stage, spec, issuer.Key);
        var window = (long)ReceiptWindow(deduplicationWindow, null).TotalMilliseconds;
        string? winner = null;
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
            // After the commit: the creator is a row another transaction wrote into the owner's inbox.
            wake?.Invoke(actor);
            return new(Contract.AdmissionOutcome.Accepted, new(reference));
        }
        if (winner is not null) return new(Contract.AdmissionOutcome.Duplicate, new(winner));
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
            var current = await statements.PinAsync(db, loadIssuer: false, ct);
            return await statements.ReadStartReceiptAsync(db, current, tenant, digest, liveOnly, ct);
        }

        async ValueTask<bool> WriteCreatorAsync(SharedStoreTransaction shared, CancellationToken ct)
        {
            var transaction = SharedTransactions.Open(shared);
            winner = null;
            await using var db = create();
            RequirePressureProfile(db);
            var statements = RootAdmissionStatements.For(db);
            db.Database.SetDbConnection(transaction.Connection ?? throw new InvalidOperationException("Missing shared PostgreSQL connection."));
            await using var joined = await db.Database.UseTransactionAsync(transaction, ct);
            var current = await statements.PinAsync(db, loadIssuer: true, ct);
            if (current?.Issuer is not { } actual || !current.SameStore(prepared) ||
                actual.Partitions != issuer.Partitions || !CryptographicOperations.FixedTimeEquals(actual.Key, issuer.Key))
            {
                // Fail this start and read the store again for the next one: a reinstalled store has a new issuer.
                Interlocked.CompareExchange(ref _atomicStartSource, null, prepared);
                throw new StoreFormatException("The shared PostgreSQL connection did not resolve the selected root store.");
            }
            var write = await statements.WriteStartAsync(db, current, new(tenant, digest, reference, window,
                creator, fingerprint, header, payload, null), ct);
            if (write.Enqueued) return true;
            if (write.Claimed) throw new StoreFormatException("The shared transaction must write its accepted creator.");
            winner = await statements.ReadStartReceiptAsync(db, current, tenant, digest, liveOnly: false, ct);
            return false; // Rolling back also discards the unused pin.
        }
    }

    private async Task<RootSource> ReadAtomicStartSourceAsync(CancellationToken token)
    {
        await using var db = create();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var source = await RootAdmissionStatements.For(db).PinAsync(db, loadIssuer: true, token)
            ?? throw new StoreFormatException("Atomic published starts require the pinned PostgreSQL root store.");
        return Interlocked.CompareExchange(ref _atomicStartSource, source, null) ?? source;
    }
}
