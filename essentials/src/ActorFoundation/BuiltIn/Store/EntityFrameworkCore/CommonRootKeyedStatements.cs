using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The caller-key statements PostgreSQL and SQLite share: both run the same text. Each engine supplies its clock and its enqueue.
/// </summary>
internal abstract class CommonRootKeyedStatements : RootKeyedStatements
{
    internal override Task<StoredBinding?> ReadBindingAsync(KernelDb db, string tenant, string keyDigest, CancellationToken token) =>
        db.Database.SqlQuery<StoredBinding>($"""
            SELECT b."KeyBytes", b."Actor", b."Partition", b."Generation", b."Reference", b."ReuseAfter"
            FROM "elsa_engine_key_binding" b WHERE b."Tenant" = {tenant} AND b."KeyDigest" = {keyDigest}
            """).SingleOrDefaultAsync(token);

    internal override Task<Receipt?> ReadReceiptAsync(KernelDb db, string actor, string operation, CancellationToken token) =>
        db.Database.SqlQuery<Receipt>($"""
            SELECT r."Fingerprint", r."Generation", r."Reference"
            FROM "elsa_engine_key_receipt" r WHERE r."Actor" = {actor} AND r."Operation" = {operation}
            """).SingleOrDefaultAsync(token);

    internal override Task<Predecessor> ReadPredecessorAsync(KernelDb db, string tenant, RootKeyedAdmission.Life prior, int partition, CancellationToken token) =>
        db.Database.SqlQuery<Predecessor>($"""
            SELECT NOT EXISTS (SELECT 1 FROM "elsa_engine_root" b
                    WHERE b."Tenant" = {tenant} AND b."Reference" = {prior.Reference} AND b."Actor" = {prior.Address.Id}
                        AND b."Partition" = {partition} AND b."Creation" = 1
                        AND NOT EXISTS (SELECT 1 FROM "elsa_engine_actor" i WHERE i."Id" = b."Actor" AND i."Partition" = b."Partition"
                            AND i."Tenant" = b."Tenant" AND i."Reference" = b."Reference" AND i."Retired")) AS "Retired",
                EXISTS (SELECT 1 FROM "elsa_engine_child_cascade" c
                    WHERE c."Reference" = {prior.Reference}) AS "HasCascadeObligation"
            """).SingleAsync(token);

    internal override Task<int> InsertBirthAsync(KernelDb db, string tenant, RootKeyedAdmission.Life life, int partition,
        string creator, string? birth, string? executable, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_root" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint", "Executable")
            SELECT {tenant}, {life.Reference}, {life.Address.Id}, {partition}, 1, {creator}, {birth},
                {executable}
            """, token);

    internal override Task<int> InsertBindingAsync(KernelDb db, string tenant, string keyDigest, byte[] keyBytes, string logicalActor,
        int partition, RootKeyedAdmission.Life life, long reuseAfter,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_key_binding" ("Tenant", "KeyDigest", "KeyBytes", "Actor", "Partition", "Generation", "Reference", "ReuseAfter")
            SELECT {tenant}, {keyDigest}, {keyBytes}, {logicalActor}, {partition}, {life.Generation}, {life.Reference}, {reuseAfter}
            """, token);

    internal override Task<int> AdvanceBindingAsync(KernelDb db, string tenant, string keyDigest, string logicalActor,
        RootKeyedAdmission.Life current, RootKeyedAdmission.Life life, long reuseAfter,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_key_binding" SET "Generation" = {life.Generation}, "Reference" = {life.Reference}, "ReuseAfter" = {reuseAfter}
            WHERE "Tenant" = {tenant} AND "KeyDigest" = {keyDigest} AND "Actor" = {logicalActor}
                AND "Generation" = {current.Generation} AND "Reference" = {current.Reference}
            """, token);

    internal override Task<int> InsertReceiptAsync(KernelDb db, string actor, string operation, string fingerprint,
        RootKeyedAdmission.Life life, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_key_receipt" ("Actor", "Operation", "Fingerprint", "Generation", "Reference")
            SELECT {actor}, {operation}, {fingerprint}, {life.Generation}, {life.Reference}
            """, token);
}

/// <summary>The PostgreSQL caller-key statements: the shared text, the PostgreSQL clock and one enqueue statement.</summary>
internal sealed class PostgresRootKeyedStatements : CommonRootKeyedStatements
{
    internal static readonly PostgresRootKeyedStatements Instance = new();

    private PostgresRootKeyedStatements() { }

    internal override Task<long> ReadClockAsync(KernelDb db, CancellationToken token) => RootAdmissionStatements.For(db).ReadClockAsync(db, token);

    internal override async Task EnqueueAsync(KernelDb db, string actor, int partition, string id, long scope, string kind,
        string header, string? payload, long? due, long? keepUntil, string? replyTo,
        CancellationToken token) =>
        RootKeyedAdmission.RequireWritten(await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_message" ("Id", "InboxScope", "Target", "Partition", "Kind", "Due", "Payload", "Start", "ReplyTo",
                "Done", "Seen", "Attempts", "Trial", "JobGeneration", "KeepUntil")
            SELECT {id}, {scope}, {actor}, {partition}, {kind}, {due ?? 0}, {payload}, {header}, {replyTo},
                false, 0, 0, 0, 0, {keepUntil}
            """, token) == 1);
}

/// <summary>The SQLite caller-key statements: the shared text, the SQLite clock and the SQLite admission enqueue.</summary>
internal sealed class SqliteRootKeyedStatements : CommonRootKeyedStatements
{
    internal static readonly SqliteRootKeyedStatements Instance = new();

    private SqliteRootKeyedStatements() { }

    internal override Task<long> ReadClockAsync(KernelDb db, CancellationToken token) => SqliteRootAdmission.ReadClockAsync(db, token);

    internal override Task EnqueueAsync(KernelDb db, string actor, int partition, string id, long scope, string kind, string header,
        string? payload, long? due, long? keepUntil, string? replyTo,
        CancellationToken token) =>
        SqliteRootAdmission.EnqueueAsync(db, actor, partition, id, scope, kind, header, payload, due, keepUntil, replyTo, token);
}
