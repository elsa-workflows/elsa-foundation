using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The caller-key statements PostgreSQL and SQLite share: both run the same text, bound to their own source by the caller's
/// fence. Each engine supplies its clock and its enqueue.
/// </summary>
internal abstract class CommonRootKeyedStatements : RootKeyedStatements
{
    internal override Task<StoredBinding> ReadBindingAsync(KernelDb db, string tenant, string keyDigest,
        Func<FormattableString, FormattableString> fence, CancellationToken token) =>
        db.Database.SqlQuery<StoredBinding>(fence($"""
            SELECT source."SourceReady", b."KeyBytes", b."Actor", b."Partition", b."Generation", b."Reference", b."ReuseAfter"
            FROM (/*key-source*/) source LEFT JOIN "FoundationKeyBindings" b
                ON source."SourceReady" AND b."Tenant" = {tenant} AND b."KeyDigest" = {keyDigest}
            """)).SingleAsync(token);

    internal override Task<Receipt> ReadReceiptAsync(KernelDb db, string actor, string operation,
        Func<FormattableString, FormattableString> fence, CancellationToken token) =>
        db.Database.SqlQuery<Receipt>(fence($"""
            SELECT source."SourceReady", r."Fingerprint", r."Generation", r."Reference"
            FROM (/*key-source*/) source LEFT JOIN "FoundationKeyReceipts" r
                ON source."SourceReady" AND r."Actor" = {actor} AND r."Operation" = {operation}
            """)).SingleAsync(token);

    internal override Task<Predecessor> ReadPredecessorAsync(KernelDb db, string tenant, RootKeyedAdmission.Life prior, int partition,
        Func<FormattableString, FormattableString> fence, CancellationToken token) =>
        db.Database.SqlQuery<Predecessor>(fence($"""
            SELECT source."SourceReady",
                source."SourceReady" AND EXISTS (SELECT 1 FROM "Instances" i JOIN "FoundationRootBirths" b
                    ON b."Actor" = i."Id" AND b."Partition" = i."Partition" AND b."Creation" = 1
                        AND b."Tenant" = i."FoundationTenant" AND b."Reference" = i."FoundationReference"
                    WHERE b."Tenant" = {tenant} AND b."Reference" = {prior.Reference}
                        AND i."Id" = {prior.Address.Id} AND i."Partition" = {partition} AND i."Retired") AS "Retired",
                source."SourceReady" AND EXISTS (SELECT 1 FROM "FoundationRootChildCascades" c
                    WHERE c."Reference" = {prior.Reference}) AS "HasCascadeObligation"
            FROM (/*key-source*/) source
            """)).SingleAsync(token);

    internal override Task<int> InsertBirthAsync(KernelDb db, string tenant, RootKeyedAdmission.Life life, int partition,
        string creator, string? birth, string? executable, Func<FormattableString, FormattableString> fence, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(fence($"""
            INSERT INTO "FoundationRootBirths" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint", "Executable")
            SELECT {tenant}, {life.Reference}, {life.Address.Id}, {partition}, 1, {creator}, {birth},
                {executable}
            WHERE (/*key-source*/)
            """), token);

    internal override Task<int> InsertBindingAsync(KernelDb db, string tenant, string keyDigest, byte[] keyBytes, string logicalActor,
        int partition, RootKeyedAdmission.Life life, long reuseAfter, Func<FormattableString, FormattableString> fence,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(fence($"""
            INSERT INTO "FoundationKeyBindings" ("Tenant", "KeyDigest", "KeyBytes", "Actor", "Partition", "Generation", "Reference", "ReuseAfter")
            SELECT {tenant}, {keyDigest}, {keyBytes}, {logicalActor}, {partition}, {life.Generation}, {life.Reference}, {reuseAfter}
            WHERE (/*key-source*/)
            """), token);

    internal override Task<int> AdvanceBindingAsync(KernelDb db, string tenant, string keyDigest, string logicalActor,
        RootKeyedAdmission.Life current, RootKeyedAdmission.Life life, long reuseAfter, Func<FormattableString, FormattableString> fence,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(fence($"""
            UPDATE "FoundationKeyBindings" SET "Generation" = {life.Generation}, "Reference" = {life.Reference}, "ReuseAfter" = {reuseAfter}
            WHERE "Tenant" = {tenant} AND "KeyDigest" = {keyDigest} AND "Actor" = {logicalActor}
                AND "Generation" = {current.Generation} AND "Reference" = {current.Reference} AND (/*key-source*/)
            """), token);

    internal override Task<int> InsertReceiptAsync(KernelDb db, string actor, string operation, string fingerprint,
        RootKeyedAdmission.Life life, Func<FormattableString, FormattableString> fence, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(fence($"""
            INSERT INTO "FoundationKeyReceipts" ("Actor", "Operation", "Fingerprint", "Generation", "Reference")
            SELECT {actor}, {operation}, {fingerprint}, {life.Generation}, {life.Reference} WHERE (/*key-source*/)
            """), token);
}

/// <summary>The PostgreSQL caller-key statements: the shared text, the PostgreSQL clock and a fenced enqueue.</summary>
internal sealed class PostgresRootKeyedStatements : CommonRootKeyedStatements
{
    internal static readonly PostgresRootKeyedStatements Instance = new();

    private PostgresRootKeyedStatements() { }

    internal override Task<long> ReadClockAsync(KernelDb db, CancellationToken token) => RootAdmissionStatements.For(db).ReadClockAsync(db, token);

    internal override async Task EnqueueAsync(KernelDb db, string actor, int partition, string id, long scope, string kind,
        string header, string? payload, long? due, long? keepUntil, string? replyTo, Func<FormattableString, FormattableString> fence,
        CancellationToken token) =>
        RootKeyedAdmission.RequireSource(await db.Database.ExecuteSqlInterpolatedAsync(fence($"""
            INSERT INTO "Messages" ("Id", "InboxScope", "Target", "Partition", "Kind", "Due", "Payload", "Start", "ReplyTo",
                "Done", "Seen", "Attempts", "Trial", "JobGeneration", "KeepUntil")
            SELECT {id}, {scope}, {actor}, {partition}, {kind}, {due ?? 0}, {payload}, {header}, {replyTo},
                false, 0, 0, 0, 0, {keepUntil} WHERE (/*key-source*/)
            """), token) == 1);
}

/// <summary>The SQLite caller-key statements: the shared text, the SQLite clock and the SQLite admission enqueue.</summary>
internal sealed class SqliteRootKeyedStatements : CommonRootKeyedStatements
{
    internal static readonly SqliteRootKeyedStatements Instance = new();

    private SqliteRootKeyedStatements() { }

    internal override Task<long> ReadClockAsync(KernelDb db, CancellationToken token) => SqliteRootAdmission.ReadClockAsync(db, token);

    internal override Task EnqueueAsync(KernelDb db, string actor, int partition, string id, long scope, string kind, string header,
        string? payload, long? due, long? keepUntil, string? replyTo, Func<FormattableString, FormattableString> fence,
        CancellationToken token) =>
        SqliteRootAdmission.EnqueueAsync(db, actor, partition, id, scope, kind, header, payload, due, keepUntil, replyTo, token);
}
