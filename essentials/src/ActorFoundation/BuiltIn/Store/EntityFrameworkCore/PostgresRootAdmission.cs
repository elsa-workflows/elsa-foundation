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

    /// <summary>Admits a start, or returns null when its caller stopped waiting first.</summary>
    internal Task<Contract.Admission?> StartAsync(RootStart start, CancellationToken token) =>
        new RootStartAdmission(new RootStartStore(create, wake), deduplicationWindow, pressure).AdmitAsync(start, token);

    /// <summary>Admits a start whose executable the host protects first.</summary>
    internal Task<Contract.Admission?> StartProtectedAsync(ProtectedStart start, ProtectRootStartAsync protect, CancellationToken token,
        CancellationToken caller) => ProtectedStarts.AdmitAsync(start, protect, token, caller, WakeOwner);

    /// <inheritdoc cref="ExclusiveStarts.ClaimAsync"/>
    internal Task<string?> ClaimExclusiveKeyAsync(string tenant, string reference, string exclusiveKey, CancellationToken token) =>
        RunAsync(create, wake: null, async (db, ct) =>
        {
            await RootAdmissionStatements.For(db).LockFormatAsync(db, ct);
            return await ExclusiveStarts.ClaimAsync(db, tenant, reference, exclusiveKey, ct);
        }, token);

    private async Task CommitAsync(KernelDb db, IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
        await transaction.CommitAsync(cancellationToken);
        wake?.Send(db.InboxWrites);
    }

    private sealed class RootStartStore(Func<KernelDb> create, OwnerWake? wake) : IRootStartStore
    {
        public Task<T> RunAsync<T>(Func<IRootStartTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token) =>
            PostgresRootAdmission.RunAsync(create, wake, async (db, ct) =>
                await work(new RootStartTransaction(db, await RootAdmissionStatements.For(db).LockFormatAndReadIssuerAsync(db, ct)), ct), token);
    }

    private sealed class RootStartTransaction(KernelDb db, RootIssuer issuer) : IRootStartTransaction
    {
        private readonly RootAdmissionStatements _statements = RootAdmissionStatements.For(db);

        public Task<RootIssuer> ReadIssuerAsync(CancellationToken token) => Task.FromResult(issuer);

        public Task<long> ReadClockAsync(CancellationToken token) => _statements.ReadClockAsync(db, token);

        public Task<string?> FindStartedAsync(string tenant, string operationDigest, CancellationToken token) =>
            _statements.ReadStartReceiptAsync(db, tenant, operationDigest, liveOnly: true, token);

        public Task<string?> TryCreateRootAsync(string tenant, string operationDigest, RootCreation root, TimeSpan keepFor, CancellationToken token) =>
            ExclusiveStarts.CreateAsync(db, tenant, root.Creator.Start!, root.Reference, ct => FindStartedAsync(tenant, operationDigest, ct),
                ct => WriteRootAsync(tenant, operationDigest, root, keepFor, ct), token);

        // One statement claims the receipt and writes the birth and the first message.
        private async Task<string?> WriteRootAsync(string tenant, string operationDigest, RootCreation root, TimeSpan keepFor, CancellationToken token)
        {
            var (header, payload) = root.Encode();
            var write = await _statements.WriteStartAsync(db, new(tenant, operationDigest, root.Reference,
                (long)keepFor.TotalMilliseconds, root.Creator, root.Fingerprint, header, payload, root.Creator.ReplyTo), token);
            if (!write.Claimed)
                return await _statements.ReadStartReceiptAsync(db, tenant, operationDigest, liveOnly: false, token)
                    ?? throw new InvalidOperationException("The conflicting root receipt no longer exists.");
            if (!write.Enqueued) throw new InvalidOperationException("A root start must commit its first message with the receipt.");
            db.InboxWrites.Add(root.Creator.Target.Partition);
            return null;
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
