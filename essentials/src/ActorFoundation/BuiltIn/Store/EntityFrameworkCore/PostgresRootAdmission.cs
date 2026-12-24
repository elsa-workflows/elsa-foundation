using System.Security.Cryptography;
using System.Text;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.Foundation.Hosting.RootAdmissionWire;
using static Kernel.EntityFramework.PostgresRootAdmissionStatements;

namespace Kernel.EntityFramework;

/// <summary>Store operations for externally generated root starts in the single-host PostgreSQL preview.
/// The calling host supplies the tenant from its bound ingress scope. Schema installation is explicit.</summary>
internal sealed partial class PostgresRootAdmission(Func<KernelDb> create, TimeSpan deduplicationWindow,
    RootAdmissionPressure? pressure = null, OwnerWake? wake = null)
{
    internal RootAdmissionPressure? Pressure => pressure;

    internal OwnerWake? Wake => wake;

    internal bool UsesDatabaseFactory(Func<KernelDb> factory) => create == factory;

    internal sealed record Receipt(string Reference, bool Duplicate);
    // A repeated start with more input than this is recognized before its creator is encoded and sent, also when the encoded
    // creator would be too large to store.
    private const int BatchedStartInputCodeUnits = 8 * 1024;

    internal static void RequireActorType(string actorType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorType);
        if (!FoundationMetadataLimits.FitsName(actorType))
            throw new ArgumentException("Invalid PostgreSQL root actor type.", nameof(actorType));
    }

    internal async Task<FoundationReadCursor> OpenJournalCursorAsync(CancellationToken cancellationToken)
    {
        await using var db = create();
        return await OpenJournalCursorAsync(db, cancellationToken);
    }

    internal static Task<FoundationReadCursor> OpenJournalCursorAsync(KernelDb db, CancellationToken cancellationToken) =>
        ReadVersionedCursorAsync(db, cancellationToken);

    private static async Task<FoundationReadCursor> ReadVersionedCursorAsync(KernelDb db, CancellationToken cancellationToken)
    {
        await EfStore.RequireStoreVersionsAsync(db, cancellationToken);
        return await ReadCursorAsync(db, cancellationToken);
    }

    private static async Task<FoundationReadCursor> ReadCursorAsync(KernelDb db, CancellationToken cancellationToken) =>
        new(HMACSHA256.HashData(await RootAdmissionStatements.For(db).ReadIssuerKeyAsync(db, cancellationToken),
            "elsa-preview/journal-cursor/1"u8));

    internal const string RootIssuerMissing = "The root issuer is missing from the checkpoint's store schema.";

    internal static Task<byte[]> ReadRootIssuerKeyAsync(KernelDb db, CancellationToken cancellationToken) =>
        RootAdmissionStatements.For(db).ReadIssuerKeyAsync(db, cancellationToken);

    internal static async Task<int> ReadInstalledPartitionCountAsync(KernelDb db, CancellationToken cancellationToken)
    {
        var count = await RootAdmissionStatements.For(db).ReadInstalledPartitionsAsync(db, cancellationToken);
        if (count == 0) throw new StoreFormatException("The root issuer and installed virtual partitions must match the checkpoint schema.");
        return count;
    }

    internal async Task<Receipt> AdmitAsync(string tenant, string operation, StartSpec spec, long? due = null,
        TimeSpan? keepFor = null, CancellationToken cancellationToken = default) =>
        (await AdmitCoreAsync(tenant, operation, spec, due, keepFor, null, cancellationToken))!;

    /// <summary>
    /// A root start that holds its caller (<see cref="RootCapabilities.ReplyProtocol"/>): the
    /// creator carries the request's reply route, and the owner answers the caller on the start as it answers one on a direct
    /// input. A repeat of the operation returns the root that operation started, as a start does, and attaches this caller
    /// to nothing. Null when the request's deadline has passed by database time: nothing is admitted.
    /// </summary>
    internal Task<Receipt?> AdmitRootRequestAsync(string tenant, string operation, StartSpec spec, string node, Request request,
        bool early, CancellationToken cancellationToken, TimeSpan? keepFor = null, ProtectRootStartAsync? protectRootStart = null)
    {
        if (request.Tenant != tenant || request.Done || !IsValidReplyNode(node))
            throw new ArgumentException("A held root start needs an open request of its tenant and an issued reply node.", nameof(request));
        var address = request.ReplyAddress(node, early);
        if (protectRootStart is null)
            return AdmitCoreAsync(tenant, operation, spec, null, keepFor, new(address, request.Deadline), cancellationToken);
        return AdmitProtectedAsync();

        async Task<Receipt?> AdmitProtectedAsync()
        {
            var start = new ProtectedStart(tenant, operation, spec, keepFor, new(address, request.Deadline));
            return await ProtectedStarts.AdmitAsync(start, protectRootStart, cancellationToken, cancellationToken, WakeOwner) is { } admission
                ? new(admission.Actor!.Value.Id, admission.Outcome == Contract.AdmissionOutcome.Duplicate) : null;
        }
    }

    private async Task CommitAsync(KernelDb db, IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
        await transaction.CommitAsync(cancellationToken);
        wake?.Send(db.InboxWrites);
    }

    private async Task<Receipt?> AdmitCoreAsync(string tenant, string operation, StartSpec spec, long? due,
        TimeSpan? keepFor, DirectReply? reply, CancellationToken cancellationToken)
    {
        FoundationRootCreator.RequireCreator(operation, spec);
        var window = ReceiptWindow(deduplicationWindow, keepFor);

        var digest = FoundationRootCreator.OperationDigest(operation);
        var name = tenant + "_" + Guid.NewGuid().ToString("N");
        using var attempt = pressure?.Begin(tenant, RootAdmissionKind.Start);
        await using var db = create();
        var statements = RootAdmissionStatements.For(db);
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        var issuer = await statements.LockFormatAndReadIssuerAsync(db, cancellationToken);
        if (reply is not null && !await statements.IsBeforeDeadlineAsync(db, reply.Deadline, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }
        var preferred = InstanceRef.Spread(name, issuer.Partitions);
        var actor = InstanceRef.In(attempt?.Place(preferred, issuer.Partitions) ?? preferred, name);
        try { attempt?.Require(actor.Partition); }
        catch (RootAdmissionRefused)
        {
            // Preserve the one-round-trip claim/write on the accepted small-start path. A refused attempt
            // only reads the already installed receipt and has made no change to the store.
            var existing = await statements.ReadStartReceiptAsync(db, tenant, digest, liveOnly: true, cancellationToken);
            if (existing is null) throw;
            return new(existing, true);
        }
        var reference = FoundationRootCreator.ReferenceFor(issuer.Key, tenant, new(actor.Id, 1));
        var windowMs = (long)window.TotalMilliseconds;
        if (spec.Input is { Length: > BatchedStartInputCodeUnits } &&
            await statements.ReadStartReceiptAsync(db, tenant, digest, liveOnly: true, cancellationToken) is { } live)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(live, true);
        }

        var creator = FoundationRootCreator.Create(actor, operation, digest, spec, due, reply?.Address);
        var fingerprint = CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload)!;
        var (header, payload) = EncodeCreator(creator);
        if (!FitsEnvelope(header, payload, reply?.Address)) throw new MetadataLimitExceeded(nameof(spec), EfStore.RootContentBytes);

        var write = await statements.WriteStartAsync(db, new(tenant, digest, reference, windowMs,
            creator, fingerprint, header, payload, reply?.Address), cancellationToken);
        if (!write.Claimed) return await Replay();
        if (!write.Enqueued)
            throw new InvalidOperationException("A generated root start must commit its creator with the receipt.");
        db.InboxWrites.Add(actor.Partition);
        await CommitAsync(db, transaction, cancellationToken);
        attempt?.Committed();
        return new(reference, false);

        async Task<Receipt> Replay()
        {
            var existing = await statements.ReadStartReceiptAsync(db, tenant, digest, liveOnly: false, cancellationToken)
                ?? throw new InvalidOperationException("The conflicting root receipt no longer exists.");
            await transaction.CommitAsync(cancellationToken);
            return new(existing, true);
        }
    }

    internal async Task<CreationAddress?> ResolveAsync(string tenant, string reference, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        return await RootAdmissionStatements.For(db).ReadFirstCreationAsync(db, tenant, reference, cancellationToken);
    }

    internal static bool IsStoredCreator(string? start) => start?.StartsWith(CreatorPrefix, StringComparison.Ordinal) == true;

    internal async Task<Message?> ReadPendingCreatorAsync(string tenant, string reference, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await using var pinned = await EfStore.BeginPinnedRootOperationAsync(db, cancellationToken);
        return await ReadPendingCreatorAsync(db, tenant, reference, cancellationToken);
    }

    internal static async Task<Message?> ReadPendingCreatorAsync(KernelDb db, string tenant, string reference,
        CancellationToken cancellationToken)
    {
        var row = await RootAdmissionStatements.For(db).ReadPendingCreatorAsync(db, tenant, reference, cancellationToken);
        return row is null ? null : DecodeCreator(row, true);
    }

    internal static Message DecodeCreator(MessageEntity row, bool children = false)
    {
        if (row.JobGeneration != 0 || !IsStoredCreator(row.Start) || row.Kind != Kinds.Start || row.Id != "root:" + row.Target || !children && row.Sender is not null)
            throw new StoreException(Failure.Definite, "Invalid PostgreSQL generated root creator.");
        var stored = DurableKeyJson.Read<StoredRoot>(row.Start![CreatorPrefix.Length..]);
        var digest = FoundationRootCreator.OperationDigest(stored.Id);
        var child = row.Sender is not null;
        var validIdentity = child
            ? new InstanceRef(row.Target).ChildAddress && CreationProtocol.IsPhysicalAddress(row.Target) && stored.Spec.Creation?.Intent ==
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.Target))) &&
                (stored.Spec.Parent == row.Sender && stored.Spec.ParentCreation == 1 || stored.Spec.Parent is null && stored.Spec.ParentCreation == 0) &&
                row.ReplyTo is null && row.Due == 0 && !stored.ExplicitZeroDue
            : stored.Spec.Parent is null && stored.Spec.ParentCreation == 0 && stored.Spec.Creation?.Intent == digest;
        if (stored.Spec is not { Creation: { Generation: 1, Previous: 0 } } || !validIdentity ||
            (stored.EscapedInput ? row.Payload is not null : stored.Spec.Input is not null))
            throw new StoreException(Failure.Definite, "Invalid PostgreSQL generated root creation or input.");
        var spec = stored.Spec with { Input = stored.EscapedInput ? stored.Spec.Input : row.Payload };
        return child
            ? new Message(stored.Id, new(row.Target), Kinds.Start, spec.Input, row.Sender, spec, TargetCreation: 1, SenderCreation: 1)
                { BindFoundationChild = true, StorageId = row.Id }
            : FoundationRootCreator.Create(new(row.Target), stored.Id, digest, spec, row.Due != 0 || stored.ExplicitZeroDue ? row.Due : null, row.ReplyTo);
    }
}
