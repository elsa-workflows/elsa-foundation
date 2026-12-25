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

    /// <summary>Admits a start, or returns null when its caller stopped waiting first.</summary>
    internal Task<Contract.Admission?> StartAsync(RootStart start, CancellationToken token, RootAdmissionPressure.Attempt? reserved = null) =>
        new RootStartAdmission(new RootStartStore(this), deduplicationWindow, pressure).AdmitAsync(start, token, reserved);

    /// <summary>Admits a message for one workflow, or returns null when its caller stopped waiting first.</summary>
    internal Task<Contract.Admission?> SendAsync(DirectMessage message, CancellationToken token, RootAdmissionPressure.Attempt? reserved = null) =>
        new MessageAdmission(new MessageStore(this), deduplicationWindow, pressure).AdmitAsync(message, token, reserved);

    private sealed class MessageStore(SqliteRootAdmission admission) : IMessageStore
    {
        public Task<T> RunAsync<T>(Func<IMessageTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token) =>
            admission.InAdmissionTransactionAsync(async (db, ct) => await work(new MessageTransaction(db, await ReadClockAsync(db, ct)), ct),
                token, readOnly: readOnly);
    }

    private sealed class MessageTransaction(KernelDb db, long now) : TargetTransaction(db, now), IMessageTransaction
    {
        public Task<bool> HasReceiptAsync(string reference, string digest, CancellationToken token) =>
            Database.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM "elsa_engine_direct_receipt"
                    WHERE "Reference" = {reference} AND "Operation" = {digest} AND "Until" >= {Now}) AS "Value"
                """).SingleAsync(token);

        public async Task<long?> TryWriteReceiptAsync(string reference, string digest, long windowMs, CancellationToken token)
        {
            var until = checked(Now + windowMs);
            return await Database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "elsa_engine_direct_receipt" ("Reference", "Operation", "Until") VALUES ({reference}, {digest}, {until})
                ON CONFLICT ("Reference", "Operation") DO UPDATE SET "Until" = excluded."Until" WHERE "Until" < {Now}
                """, token) == 1 ? until : null;
        }
    }

    /// <inheritdoc cref="ExclusiveStarts.ClaimAsync"/>
    internal Task<string?> ClaimExclusiveKeyAsync(string tenant, string reference, string exclusiveKey, CancellationToken token) =>
        WriteAsync((db, ct) => ExclusiveStarts.ClaimAsync(db, tenant, reference, exclusiveKey, ct), token);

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
