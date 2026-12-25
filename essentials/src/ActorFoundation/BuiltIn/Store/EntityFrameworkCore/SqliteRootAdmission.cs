using Kernel.Foundation.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.Foundation.Hosting.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal sealed partial class SqliteRootAdmission(Func<KernelDb> create, TimeSpan deduplicationWindow,
    RootAdmissionPressure? pressure = null)
{
    private sealed record Issuer(byte[] Key, int PartitionCount);
    private sealed record StartAdmission(long Now, string? Reference, byte[]? Key, int? PartitionCount);
    private sealed record Target(string Actor, int Partition, bool HasCheckpoint, int? Status, bool Terminal, bool Pending, bool Parked, string? Header);

    internal Task<int> VerifyAsync(CancellationToken token) => VerifyAsync(bindOwner: false, auxiliaryActor: null, token);

    internal Task<int> VerifyOwnerAsync(string? auxiliaryActor, CancellationToken token) =>
        VerifyAsync(bindOwner: true, auxiliaryActor, token);

    private Task<int> VerifyAsync(bool bindOwner, string? auxiliaryActor, CancellationToken token) => WriteAsync(async (db, _, ct) =>
    {
        await RootPublicEventHost.ReadAsync(db, ct);
        await RootAuthoredStandaloneEvents.ReadTenantAsync(db, ct);
        var issuer = await ReadIssuerAsync(db, ct);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT (count(*) = {issuer.PartitionCount} AND min("Id") = 0 AND max("Id") = {issuer.PartitionCount - 1}) AS "Value"
            FROM "elsa_engine_partition"
            """).SingleAsync(ct))
            throw new StoreFormatException("The SQLite root issuer and installed virtual partitions must agree.");
        if (bindOwner)
        {
            // Preparation may have used a different connection. Check again under the owner binding write lock.
            await EfStore.RequireWorkerIndexesAsync(db, ct);
            await RootScheduleOwnerMode.BindAsync(db, auxiliaryActor, ct);
        }
        return issuer.PartitionCount;
    }, token);

    internal async Task<Contract.Admission> StartAsync(string tenant, string operation, StartSpec spec, long? due, TimeSpan? keepFor,
        CancellationToken token) => (await StartCoreAsync(tenant, operation, spec, due, keepFor, null, token))!;

    internal async Task<string?> StartRequestAsync(HeldRootRequest request, StartSpec spec, CancellationToken token,
        RootAdmissionPressure.Attempt? reserved = null)
    {
        if (!request.IsOpen) throw new ArgumentException("A held SQLite start requires an open caller bound to its tenant.", nameof(request));
        return (await StartCoreAsync(request.Tenant, request.Caller.Id, spec, null, request.KeepFor, request, token, reserved))?.Actor?.Id;
    }

    private async Task<Contract.Admission?> StartCoreAsync(string tenant, string operation, StartSpec spec, long? due, TimeSpan? keepFor,
        HeldRootRequest? reply, CancellationToken token, RootAdmissionPressure.Attempt? reserved = null)
    {
        FoundationRootCreator.RequireCreator(operation, spec);
        var window = ReceiptWindow(deduplicationWindow, keepFor);
        var digest = FoundationRootCreator.OperationDigest(operation);
        using var localAttempt = reserved is null ? pressure?.Begin(tenant, RootAdmissionKind.Start) : null;
        var attempt = reserved ?? localAttempt;
        return await WriteAsync<Contract.Admission?>(async (db, ct) =>
        {
            var admission = await ReadStartAdmissionAsync(db, tenant, digest, ct);
            if (reply?.Caller.Deadline <= admission.Now) return null;
            if (admission.Reference is { } existing) return new(Contract.AdmissionOutcome.Duplicate, new Contract.ActorRef(existing));

            attempt?.RequireCapacity();
            if (admission is not { Key: { } key, PartitionCount: { } partitions })
                throw new StoreFormatException("The SQLite root issuer is missing or invalid.");
            var root = RootCreation.ForStart(tenant, PlaceStart(tenant, partitions, attempt), operation, spec, new(key, partitions),
                reply?.Address, due);
            _ = root.Encode(); // A start that is too large takes no place in the rate limit.
            attempt?.Require(root.Creator.Target.Partition);
            await WriteStartAsync(db, tenant, digest, root, checked(admission.Now + (long)window.TotalMilliseconds), ct);
            return new(Contract.AdmissionOutcome.Accepted, new Contract.ActorRef(root.Reference));
        }, token, attempt);
    }

    internal Task<EventRegistrationResult> ApplyEventStartsAsync(string tenant, string slot, long revision,
        IReadOnlyList<EventStartRegistration> registrations, CancellationToken token) =>
        WriteAsync((db, ct) => RootEventStarts.ApplyAsync(db, tenant, slot, revision, registrations, ct), token);

    internal Task<IReadOnlyList<EventStartTarget>> ListEventStartsAsync(string tenant, string? after, CancellationToken token) =>
        InAdmissionTransactionAsync((db, ct) => RootEventStarts.ListAsync(db, tenant, after, ct), token, readOnly: true);

    internal Task<long> ReadEventStartTailAsync(string tenant, CancellationToken token) =>
        InAdmissionTransactionAsync((db, ct) => RootEventStarts.ReadPendingTailAsync(db, tenant, ct), token, readOnly: true);

    internal Task<IReadOnlyList<EventStartScanItem>> ReadEventStartPageAsync(string tenant, long after, long through, int limit,
        CancellationToken token) =>
        InAdmissionTransactionAsync((db, ct) => RootEventStarts.ReadPendingPageAsync(db, tenant, after, through, limit, ct),
            token, readOnly: true);

    internal Task<(EventStartTarget? Pending, string? Settled)> ReadEventStartAsync(string tenant, string target, CancellationToken token) =>
        InAdmissionTransactionAsync((db, ct) => RootEventStarts.ReadWorkAsync(db, tenant, target, ct), token, readOnly: true);

    internal Task<bool> ConfirmEventStartRegistrationDrainedAsync(string tenant, string slot, long revision, CancellationToken token) =>
        InAdmissionTransactionAsync((db, ct) => RootEventStarts.ConfirmDrainedAsync(db, tenant, slot, revision, ct), token, readOnly: true);

    internal Task<int> PruneSettledEventStartsAsync(string tenant, CancellationToken token) =>
        WriteAsync((db, _, ct) => RootEventStarts.PruneSettledAsync(db, tenant, ct), token);

    internal Task<string?> ReadRootBirthFingerprintAsync(string tenant, string reference, CancellationToken token) =>
        InAdmissionTransactionAsync((db, ct) => db.Database.SqlQuery<string>($"""
            SELECT "Fingerprint" AS "Value" FROM "elsa_engine_root" WHERE "Tenant" = {tenant} AND "Reference" = {reference}
            """).SingleOrDefaultAsync(ct), token, readOnly: true);

    private static InstanceRef PlaceStart(string tenant, int partitions, RootAdmissionPressure.Attempt? attempt)
    {
        var name = tenant + "_" + Guid.NewGuid().ToString("N");
        var preferred = InstanceRef.Spread(name, partitions);
        return InstanceRef.In(attempt?.Place(preferred, partitions) ?? preferred, name);
    }

    private static Task<StartAdmission> ReadStartAdmissionAsync(KernelDb db, string tenant, string digest, CancellationToken ct) =>
        db.Database.SqlQuery<StartAdmission>(EfStore.UseSqliteRootClock($"""
                WITH clock AS MATERIALIZED (SELECT /*sqlite-root-clock*/ AS "Now")
                SELECT clock."Now", receipt."Reference", issuer."Key", issuer."PartitionCount"
                FROM clock
                LEFT JOIN "elsa_engine_start_receipt" receipt ON receipt."Tenant" = {tenant}
                    AND receipt."Operation" = {digest} AND receipt."Until" >= clock."Now"
                LEFT JOIN "elsa_engine_reference_issuer" issuer ON receipt."Reference" IS NULL
                    AND issuer."Singleton" = 1 AND length(issuer."Key") = 32 AND issuer."PartitionCount" > 0
                """)).SingleAsync(ct);

    internal async Task<Contract.Admission> SendAsync(string tenant, Contract.ActorRef reference, string id, string kind, string? payload,
        long? due, TimeSpan? keepFor, CancellationToken token) =>
        (await SendCoreAsync(tenant, reference, id, kind, payload, due, keepFor, null, token))!;

    internal async Task<HeldRootAdmission> SendRequestAsync(HeldRootRequest request, string reference, string kind, string? payload,
        CancellationToken token, RootAdmissionPressure.Attempt? reserved = null)
    {
        if (!request.IsOpen) return HeldRootAdmission.Refused;
        return (await SendCoreAsync(request.Tenant, new(reference), request.Caller.Id, kind, payload, null, request.KeepFor, request, token, reserved))?.Outcome switch
        {
            Contract.AdmissionOutcome.Accepted => HeldRootAdmission.Accepted,
            Contract.AdmissionOutcome.Duplicate => HeldRootAdmission.Duplicate,
            null => HeldRootAdmission.Expired,
            _ => HeldRootAdmission.Refused
        };
    }

    internal async Task<HeldRootAdmission> PublishRequestAsync(HeldRootRequest request, string key, string? payload,
        CancellationToken token, RootAdmissionPressure.Attempt? reserved)
    {
        if (!RootEventAdmission.IsValidPublicRequest(request, key, payload)) return HeldRootAdmission.Refused;
        try
        {
            return await WriteAsync((db, now, ct) => RootEventAdmission.PublishHeldPublicAsync(db, request, key, payload, now, deduplicationWindow, reserved, ct), token, reserved);
        }
        catch (RootEventAdmission.HeldPublicEventExpired) { return HeldRootAdmission.Expired; }
    }

    private async Task<Contract.Admission?> SendCoreAsync(string tenant, Contract.ActorRef reference, string id, string kind, string? payload,
        long? due, TimeSpan? keepFor, HeldRootRequest? reply, CancellationToken token, RootAdmissionPressure.Attempt? reserved = null)
    {
        if (!FoundationRootCreator.IsGeneratedReference(reference.Id) || !FoundationMetadataLimits.IsOutsideMessageId(id) ||
            !FoundationMetadataLimits.IsOrdinaryKind(kind) || !FoundationMetadataLimits.FitsContent(payload))
            return new(Contract.AdmissionOutcome.Refused);

        var window = ReceiptWindow(deduplicationWindow, keepFor);
        var digest = FoundationRootCreator.OperationDigest(id);
        using var localAttempt = reserved is null ? pressure?.Begin(tenant, RootAdmissionKind.Input) : null;
        var attempt = reserved ?? localAttempt;
        return await WriteAsync<Contract.Admission?>(async (db, now, ct) =>
        {
            var target = await ReadTargetAsync(db, tenant, reference.Id, ct);
            if (target is null)
                return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.TargetMismatch);

            var canReceive = AcceptsDirectInput(target, reply is not null);
            if (canReceive && reply is not null && reply.Caller.Deadline <= now) return null;
            var liveReceipt = (canReceive || target.Terminal || target.Status is null)
                && await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS (SELECT 1 FROM "elsa_engine_direct_receipt"
                        WHERE "Reference" = {reference.Id} AND "Operation" = {digest} AND "Until" >= {now}) AS "Value"
                    """).SingleAsync(ct);
            if (liveReceipt) return new(Contract.AdmissionOutcome.Duplicate, reference);
            if (!canReceive)
                return new(Contract.AdmissionOutcome.Refused,
                    Reason: target.Status is null ? Contract.RefusalReason.TargetMismatch : null);

            var address = reply?.Address;
            var (header, body, storedKind) = EncodeDirect(id, 1, kind, payload, due, held: address is not null);
            if (!FitsEnvelope(header, body, address)) return new(Contract.AdmissionOutcome.Refused);
            attempt?.Require(target.Partition);

            var until = checked(now + (long)window.TotalMilliseconds);
            var occurrence = $"{reference.Id}/{digest}/{Guid.NewGuid():N}";
            RequireOne(await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "elsa_engine_direct_receipt" ("Reference", "Operation", "Until")
                VALUES ({reference.Id}, {digest}, {until})
                ON CONFLICT ("Reference", "Operation") DO UPDATE SET "Until" = excluded."Until"
                """, ct));
            await EnqueueAsync(db, target.Actor, target.Partition, occurrence, InboxKey.FoundationOccurrenceScope, storedKind,
                header, body, due, until, address, ct);
            return new(Contract.AdmissionOutcome.Accepted, reference);
        }, token, attempt);
    }

    private static bool AcceptsDirectInput(Target target, bool held) =>
        target.Status == (int)InstanceStatus.Running || !held &&
        (!target.HasCheckpoint && target.Pending || target.Status == (int)InstanceStatus.Faulted && target.Parked);

    internal async ValueTask<long> ReadReplyTimeAsync(CancellationToken token)
    {
        await using var db = create();
        await db.Database.OpenConnectionAsync(token);
        await EfStore.RequireSqliteRootAdmissionAsync(db, token);
        return await ReadClockAsync(db, token);
    }

    internal static Task<long> ReadClockAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<long>(
            "SELECT " + SqliteCommitDialect.MillisecondClock + """ AS "Value" """).SingleAsync(token);

    private Task<T> WriteAsync<T>(Func<KernelDb, long, CancellationToken, Task<T>> write, CancellationToken token,
        RootAdmissionPressure.Attempt? attempt = null) =>
        WriteAsync(async (db, ct) => await write(db, await ReadClockAsync(db, ct), ct), token, attempt);

    private Task<T> WriteAsync<T>(Func<KernelDb, CancellationToken, Task<T>> write, CancellationToken token,
        RootAdmissionPressure.Attempt? attempt = null)
        => InAdmissionTransactionAsync(write, token, attempt);

    private async Task<T> InAdmissionTransactionAsync<T>(Func<KernelDb, CancellationToken, Task<T>> work, CancellationToken token,
        RootAdmissionPressure.Attempt? attempt = null, bool readOnly = false)
    {
        await using var db = create();
        if (!db.Database.IsSqlite()) throw new NotSupportedException("Root admission requires the SQLite shipped context.");
        await db.Database.OpenConnectionAsync(token);
        token.ThrowIfCancellationRequested();
        // Inventory and busy attempts only read a snapshot. Writers serialize before reading any receipt.
        await using var transaction = ((SqliteConnection)db.Database.GetDbConnection())
            .BeginTransaction(deferred: readOnly || attempt?.IsBusy == true);
        token.ThrowIfCancellationRequested();
        await using var enlistment = await db.Database.UseTransactionAsync(transaction, token);
        await EfStore.RequireSqliteRootAdmissionAsync(db, token);
        var result = await work(db, token);
        token.ThrowIfCancellationRequested();
        await transaction.CommitAsync(token);
        attempt?.Committed();
        return result;
    }

    private static async Task<Issuer> ReadIssuerAsync(KernelDb db, CancellationToken token) =>
        await db.Database.SqlQueryRaw<Issuer>("""
            SELECT "Key", "PartitionCount" FROM "elsa_engine_reference_issuer"
            WHERE "Singleton" = 1 AND length("Key") = 32 AND "PartitionCount" > 0
            """).SingleOrDefaultAsync(token) ??
        throw new StoreFormatException("The SQLite root issuer is missing or invalid.");

    internal static async Task<byte[]> ReadRootIssuerKeyAsync(KernelDb db, CancellationToken token) =>
        (await ReadIssuerAsync(db, token)).Key;

    private static Task<Target?> ReadTargetAsync(KernelDb db, string tenant, string reference, CancellationToken token,
        bool includeRetentionHeader = false)
    {
        return db.Database.SqlQuery<Target>($"""
            SELECT b."Actor", b."Partition", i."Id" IS NOT NULL AS "HasCheckpoint",
                CASE WHEN i."Partition" = b."Partition" AND i."Tenant" = b."Tenant" AND i."Reference" = b."Reference"
                    AND NOT i."Retired"
                    THEN i."Status" END AS "Status",
                (i."Status" IN ({(int)InstanceStatus.Finished}, {(int)InstanceStatus.Faulted})
                    OR i."Status" = {(int)InstanceStatus.Cancelled}
                        AND instr(i."State", {RootState.Prefix}) = 1 AND i."TerminalAt" IS NOT NULL
                        AND i."TerminalRevision" = i."Revision") IS TRUE AS "Terminal",
                EXISTS (SELECT 1 FROM "elsa_engine_message" m
                    WHERE m."Id" = b."Creator" AND m."Target" = b."Actor" AND m."Partition" = b."Partition"
                        AND m."InboxScope" = 0 AND NOT m."Done") AS "Pending",
                i."ParkAt" IS NOT NULL AS "Parked",
                CASE WHEN {includeRetentionHeader} THEN i."Header" END AS "Header"
            FROM "elsa_engine_root" b
            LEFT JOIN "elsa_engine_actor" i ON i."Id" = b."Actor"
            WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND b."Creation" = 1
            """).SingleOrDefaultAsync(token);
    }

    internal static async Task EnqueueAsync(KernelDb db, string actor, int partition, string id, long scope, string kind,
        string header, string? payload, long? due, long? keepUntil, string? replyTo, CancellationToken token)
    {
        RequireOne(await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_message" ("Id", "InboxScope", "Target", "Partition", "Seq", "Kind", "Due", "Payload", "Start",
                "Done", "Seen", "Attempts", "Trial", "JobGeneration", "KeepUntil", "ReplyTo")
            VALUES ({id}, {scope}, {actor}, {partition}, (SELECT coalesce(max("Seq"), 0) + 1 FROM "elsa_engine_message"),
                {kind}, {due ?? 0}, {payload}, {header}, 0, 0, 0, 0, 0, {keepUntil}, {replyTo})
            """, token));
    }

    private static void RequireOne(int count)
    {
        if (count != 1) throw new InvalidOperationException("A SQLite root admission must write one row per receipt, birth or message.");
    }
}
