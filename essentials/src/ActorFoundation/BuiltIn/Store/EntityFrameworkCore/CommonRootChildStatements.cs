using System.Runtime.CompilerServices;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The owned root child statements PostgreSQL and SQLite share. Each engine supplies its inbox sequence, JSON casts, the cascade
/// row lock and the proof's table scope, and writes child starts and inputs from its own JSON rows.
/// </summary>
internal abstract class CommonRootChildStatements : RootChildStatements
{
    /// <summary>The <c>"Seq"</c> column of an inbox insert, or empty.</summary>
    private protected abstract string SeqColumn { get; }

    /// <summary>The next inbox sequence value of an inbox insert, or empty.</summary>
    private protected abstract string NextSeq { get; }

    /// <summary>The cast of a JSON text parameter to the stored JSON type, or empty.</summary>
    private protected abstract string JsonCast { get; }

    /// <summary>The cast of a stored JSON column to text, or empty.</summary>
    private protected abstract string TextCast { get; }

    /// <summary>The clause that holds the read row until the transaction ends, or empty.</summary>
    private protected abstract string LockRow { get; }

    /// <summary>The table qualifier that excludes inherited tables, or empty.</summary>
    private protected abstract string Only { get; }

    private FormattableString Dialect(FormattableString query)
    {
        var sql = query.Format
            .Replace("/*seq-column*/", SeqColumn, StringComparison.Ordinal)
            .Replace("/*seq*/", NextSeq, StringComparison.Ordinal)
            .Replace("/*json-cast*/", JsonCast, StringComparison.Ordinal)
            .Replace("/*text-cast*/", TextCast, StringComparison.Ordinal)
            .Replace("/*lock*/", LockRow, StringComparison.Ordinal);
        return FormattableStringFactory.Create(sql, query.GetArguments());
    }

    // A finalized parent's registry still needs its final notice, even though the model has ended.
    internal override Task<int> InsertNoticeAsync(KernelDb db, string tenant, Message notice, string stored, bool final,
        CancellationToken token)
    {
        var target = notice.Target;
        FormattableString insert = $"""
            INSERT INTO "Messages" ("Id","InboxScope","Target","Partition","Kind","Due","Start","Sender","Done","Seen","Attempts","Trial","JobGeneration"/*seq-column*/)
            SELECT {notice.InboxKey.Id}, {InboxKey.FoundationOccurrenceScope}, b."Actor", b."Partition", {Kinds.ChildFinished}, 0,
                {stored}, {notice.Sender}, false, 0, 0, 0, 0/*seq*/
            FROM "FoundationRootBirths" b
            JOIN "Instances" i ON i."Partition" = b."Partition" AND i."Id" = b."Actor" AND i."FoundationReference" = b."Reference"
            WHERE b."Tenant" = {tenant} AND b."Actor" = {target.Id} AND b."Partition" = {target.Partition}
                AND b."Creation" = {notice.TargetCreation} AND NOT i."Retired"
                AND (i."FoundationTerminalRevision" IS NULL OR i."Children" IS NOT NULL AND {final})
            """;
        return db.Database.ExecuteSqlInterpolatedAsync(Dialect(insert), token);
    }

    internal override Task<int> OpenCascadeAsync(KernelDb db, string reference, long revision, int cursor, string children,
        string? jobs, CancellationToken token)
    {
        FormattableString insert = db.UsesRootWorkerAssignments ? (FormattableString)$"""
            INSERT INTO "FoundationRootChildCascades" ("Reference", "Revision", "Cursor", "Children", "Jobs")
            VALUES ({reference}, {revision}, {cursor}, {children}/*json-cast*/, {jobs}/*json-cast*/)
            """ : $"""
            INSERT INTO "FoundationRootChildCascades" ("Reference", "Revision", "Cursor", "Children")
            VALUES ({reference}, {revision}, {cursor}, {children}/*json-cast*/)
            """;
        return db.Database.ExecuteSqlInterpolatedAsync(Dialect(insert), token);
    }

    internal override Task<int> EnqueueCascadeAsync(KernelDb db, EfStore.WorkerRoot parent, string id, CancellationToken token)
    {
        FormattableString insert = $"""
            INSERT INTO "Messages" ("Id","InboxScope","Target","Partition","Kind","Due","Start","Sender","Done","Seen","Attempts","Trial","JobGeneration"/*seq-column*/)
            VALUES ({id}, {InboxKey.FoundationOccurrenceScope}, {parent.Actor}, {parent.Partition},
                {Kinds.Cascade}, 0, {EfStore.RootChildCascadeWire}, {parent.Actor}, false, 0, 0, 0, 0/*seq*/)
            """;
        return db.Database.ExecuteSqlInterpolatedAsync(Dialect(insert), token);
    }

    internal override Task<StoredCascade?> ReadCascadeAsync(KernelDb db, string reference, CancellationToken token)
    {
        var jobs = db.UsesRootWorkerAssignments ? "\"Jobs\"/*text-cast*/" : "NULL";
        var select = FormattableStringFactory.Create("""
            SELECT "Revision", "Cursor", "Children"/*text-cast*/ AS "Children", /*jobs*/ AS "Jobs"
            FROM "FoundationRootChildCascades" WHERE "Reference" = {0}/*lock*/
            """.Replace("/*jobs*/", jobs, StringComparison.Ordinal), reference);
        return db.Database.SqlQuery<StoredCascade>(Dialect(select)).SingleOrDefaultAsync(token);
    }

    internal override Task<int> DeleteCascadeAsync(KernelDb db, string reference, long revision, int cursor, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "FoundationRootChildCascades"
            WHERE "Reference" = {reference} AND "Revision" = {revision} AND "Cursor" = {cursor}
            """, token);

    internal override Task<int> AdvanceCascadeAsync(KernelDb db, string reference, long revision, int cursor, int next,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "FoundationRootChildCascades" SET "Cursor" = {next}
            WHERE "Reference" = {reference} AND "Revision" = {revision} AND "Cursor" = {cursor}
            """, token);

    internal override Task<ProofRead> ReadBirthProofAsync(KernelDb db, FoundationChildIssuance birth, string tenant, string child,
        int partition, long epoch, string parent, string creator, Func<FormattableString, FormattableString>? bind,
        CancellationToken token)
    {
        FormattableString query = $"""
            /* root child birth proof */
            WITH source AS MATERIALIZED (/*child-birth-source*/)
            SELECT CASE
                WHEN NOT source."SourceReady" THEN 0
                WHEN EXISTS (
                    SELECT 1 FROM /*only*/"FoundationRootBirths" b
                    JOIN /*only*/"Instances" i ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                        AND i."FoundationTenant" = b."Tenant" AND i."FoundationReference" = b."Reference"
                    JOIN /*only*/"Journal" j ON j."Instance" = i."Id" AND j."Partition" = i."Partition"
                        AND j."Revision" = -1 AND j."Entries" = '["delete"]'
                    WHERE b."Reference" = {child} AND b."Tenant" = {tenant}
                        AND b."Actor" = {birth.Child} AND b."Partition" = {partition} AND b."Creation" = 1
                        AND b."Creator" = {creator} AND b."Fingerprint" = {birth.ChildFingerprint}
                        AND i."Retired" AND i."Status" <> {(int)InstanceStatus.Running}
                        AND i."FoundationTerminalRevision" > 0 AND i."FoundationTerminalAt" IS NOT NULL
                        AND i."FoundationWriteRevision" = i."Revision") THEN 1
                WHEN NOT EXISTS (SELECT 1 FROM /*only*/"FoundationRootBirths" b WHERE b."Reference" = {child})
                    AND NOT EXISTS (SELECT 1 FROM /*only*/"FoundationRootBirths" b WHERE b."Actor" = {birth.Child})
                    AND NOT EXISTS (SELECT 1 FROM /*only*/"Instances" i WHERE i."Id" = {birth.Child} AND i."Partition" = {partition})
                    AND NOT EXISTS (SELECT 1 FROM /*only*/"Messages" m WHERE m."InboxScope" = 0 AND m."Id" = {creator})
                    AND (EXISTS (SELECT 1 FROM /*only*/"Partitions" p WHERE p."Id" = {partition} AND p."Epoch" > {epoch})
                        OR EXISTS (
                            SELECT 1 FROM /*only*/"FoundationRootBirths" b
                            JOIN /*only*/"Instances" i ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                                AND i."FoundationTenant" = b."Tenant" AND i."FoundationReference" = b."Reference"
                            WHERE b."Reference" = {parent} AND b."Tenant" = {tenant}
                                AND b."Actor" = {birth.Parent} AND b."Partition" = {partition} AND b."Creation" = 1
                                AND b."Fingerprint" = {birth.ParentFingerprint}
                                AND i."Revision" >= {birth.ParentRevision}
                                AND (i."Revision" = 1 OR i."FoundationWriteRevision" = i."Revision"))) THEN 2
                ELSE 0 END AS "Proof", source."SourceReady" FROM source
            """;
        query = FormattableStringFactory.Create(query.Format.Replace("/*only*/", Only, StringComparison.Ordinal), query.GetArguments());
        query = bind is not null ? bind(query) : FormattableStringFactory.Create(
            query.Format.Replace("/*child-birth-source*/", """SELECT true AS "SourceReady" """, StringComparison.Ordinal), query.GetArguments());
        return db.Database.SqlQuery<ProofRead>(query).SingleAsync(token);
    }
}

/// <summary>
/// The PostgreSQL owned root child statements: the shared text with JSON casts, a row lock on the cascade, inherited tables
/// excluded from the proof, and child starts and inputs from <c>jsonb_to_recordset</c> rows. The inbox sequence is the column's
/// default. The issuer key is read in the pinned root namespace, the ended registry close locks the root's row, and the birth
/// proof reads a pinned physical source.
/// </summary>
internal sealed partial class PostgresRootChildStatements : CommonRootChildStatements
{
    internal static readonly PostgresRootChildStatements Instance = new();

    private PostgresRootChildStatements() { }

    internal override async Task<byte[]> ReadIssuerKeyAsync(KernelDb db, CancellationToken token)
    {
        await using var pinned = await EfStore.BeginPinnedRootOperationAsync(db, token);
        if (pinned is null) await EfStore.RequireStoreVersionsAsync(db, token);
        return await PostgresRootAdmission.ReadRootIssuerKeyAsync(db, token);
    }

    internal override Task<InstanceEntity?> ReadEndedRegistryAsync(KernelDb db, EfStore.WorkerRoot root, CancellationToken token) =>
        db.Instances.FromSqlInterpolated($"""
            SELECT i.* FROM "Instances" i
            WHERE i."Id" = {root.Actor} AND i."Partition" = {root.Partition}
                AND i."FoundationTenant" = {root.Tenant} AND i."FoundationReference" = {root.Reference}
                AND NOT i."Retired" AND i."FoundationTerminalRevision" = i."Revision" FOR UPDATE
            """).AsNoTracking().SingleOrDefaultAsync(token);

    internal override Task<int> WriteEndedRegistryAsync(KernelDb db, EfStore.WorkerRoot root, InstanceEntity actor,
        List<CreationAddress> registry, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Instances" SET "Children" = {ChildRegistry.Write(registry)}
            WHERE "Id" = {root.Actor} AND "Partition" = {root.Partition} AND "Revision" = {actor.Revision}
                AND "FoundationTenant" = {root.Tenant} AND "FoundationReference" = {root.Reference}
                AND "Children" IS NOT DISTINCT FROM {actor.Children} AND NOT "Retired" AND "FoundationTerminalRevision" = "Revision"
            """, token);

    private protected override string SeqColumn => "";
    private protected override string NextSeq => "";
    private protected override string JsonCast => "::jsonb";
    private protected override string TextCast => "::text";
    private protected override string LockRow => " FOR UPDATE";
    private protected override string Only => "ONLY ";

    internal override async Task<bool> InsertStartsAsync(KernelDb db, string tenant, string envelopes, int count,
        CancellationToken token) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH inputs AS MATERIALIZED (
                SELECT * FROM jsonb_to_recordset({envelopes}::jsonb) AS input("Ordinal" integer, "Reference" text,
                    "Actor" text, "Partition" integer, "Creator" text, "Fingerprint" text, "Header" text, "Payload" text, "Sender" text)
            ), birth AS (
                INSERT INTO "FoundationRootBirths" ("Tenant","Reference","Actor","Partition","Creation","Creator","Fingerprint")
                SELECT {tenant}, "Reference", "Actor", "Partition", 1, "Creator", "Fingerprint" FROM inputs
                RETURNING "Reference", "Actor", "Partition", "Creator"
            )
            INSERT INTO "Messages" ("Id","InboxScope","Target","Partition","Kind","Due","Payload","Start","Sender","Done","Seen","Attempts","Trial","JobGeneration")
            SELECT birth."Creator", 0, birth."Actor", birth."Partition", {Kinds.Start}, 0, input."Payload", input."Header",
                input."Sender", false, 0, 0, 0, 0
            FROM birth JOIN inputs input ON input."Reference" = birth."Reference" ORDER BY input."Ordinal"
            """, token) == count;

    // The child may still be a creator. A terminal or retired child no longer needs the input.
    internal override Task<int> InsertInputsAsync(KernelDb db, string tenant, string envelopes, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Messages" ("Id","InboxScope","Target","Partition","Kind","Due","Start","Sender","Done","Seen","Attempts","Trial","JobGeneration")
            SELECT input."Id", {InboxKey.FoundationOccurrenceScope}, b."Actor", b."Partition", input."Kind", 0,
                input."Header", input."Sender", false, 0, 0, 0, 0
            FROM jsonb_to_recordset({envelopes}::jsonb) AS input("Ordinal" integer, "Id" text, "Actor" text, "Partition" integer,
                "Sender" text, "TargetCreation" bigint, "Kind" text, "Header" text)
            JOIN "FoundationRootBirths" b ON b."Tenant" = {tenant} AND b."Actor" = input."Actor"
                AND b."Partition" = input."Partition" AND b."Creation" = input."TargetCreation"
            LEFT JOIN "Instances" i ON i."Id" = b."Actor" AND i."Partition" = b."Partition" AND i."FoundationReference" = b."Reference"
            WHERE i."Parent" = input."Sender" AND i."FoundationTerminalRevision" IS NULL AND NOT i."Retired"
                OR i."Id" IS NULL AND EXISTS (SELECT 1 FROM "Messages" creator
                    WHERE creator."Id" = b."Creator" AND creator."Target" = b."Actor" AND creator."Partition" = b."Partition"
                        AND creator."Sender" = input."Sender" AND creator."InboxScope" = 0 AND NOT creator."Done")
            ORDER BY input."Ordinal"
            """, token);
}

/// <summary>
/// The SQLite owned root child statements: the shared text with the next inbox sequence written explicitly, and child starts
/// and inputs from <c>json_each</c> rows. The write transaction holds the cascade, and the proof reads plain tables in one
/// root read snapshot. The SQLite root runtime closes an ended registry with its own input settlement.
/// </summary>
internal sealed class SqliteRootChildStatements : CommonRootChildStatements
{
    internal static readonly SqliteRootChildStatements Instance = new();

    private SqliteRootChildStatements() { }

    internal override async Task<byte[]> ReadIssuerKeyAsync(KernelDb db, CancellationToken token)
    {
        await EfStore.RequireSqliteOperationalFormatAsync(db, token);
        return await SqliteRootAdmission.ReadRootIssuerKeyAsync(db, token);
    }

    internal override Task<InstanceEntity?> ReadEndedRegistryAsync(KernelDb db, EfStore.WorkerRoot root, CancellationToken token) =>
        throw new NotSupportedException("The locked ended child registry read requires PostgreSQL.");

    internal override Task<int> WriteEndedRegistryAsync(KernelDb db, EfStore.WorkerRoot root, InstanceEntity actor,
        List<CreationAddress> registry, CancellationToken token) =>
        throw new NotSupportedException("The locked ended child registry write requires PostgreSQL.");

    internal override Task<FoundationChildBirthProof> WithBirthProofSourceAsync(KernelDb db,
        Func<byte[], Func<FormattableString, FormattableString>?, Task<FoundationChildBirthProof>> confirm, CancellationToken token) =>
        EfStore.ReadSqliteRootSnapshotAsync(db, async _ => await confirm(
            await SqliteRootAdmission.ReadRootIssuerKeyAsync(db, token), null), token);

    private protected override string SeqColumn => """, "Seq" """;
    private protected override string NextSeq => """, (SELECT coalesce(max("Seq"), 0) + 1 FROM "Messages")""";
    private protected override string JsonCast => "";
    private protected override string TextCast => "";
    private protected override string LockRow => "";
    private protected override string Only => "";

    // The owned commit includes both writes and the creating parent's checkpoint.
    internal override async Task<bool> InsertStartsAsync(KernelDb db, string tenant, string envelopes, int count,
        CancellationToken token)
    {
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationRootBirths" ("Tenant","Reference","Actor","Partition","Creation","Creator","Fingerprint")
            SELECT {tenant}, json_extract(value, '$.Reference'), json_extract(value, '$.Actor'), json_extract(value, '$.Partition'),
                1, json_extract(value, '$.Creator'), json_extract(value, '$.Fingerprint')
            FROM json_each({envelopes})
            """, token) != count) return false;

        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH prior(Seq) AS MATERIALIZED (SELECT coalesce(max("Seq"), 0) FROM "Messages")
            INSERT INTO "Messages" ("Id","InboxScope","Target","Partition","Kind","Due","Payload","Start","Sender","Done","Seen","Attempts","Trial","JobGeneration","Seq")
            SELECT json_extract(value, '$.Creator'), 0, json_extract(value, '$.Actor'), json_extract(value, '$.Partition'),
                {Kinds.Start}, 0, json_extract(value, '$.Payload'), json_extract(value, '$.Header'), json_extract(value, '$.Sender'),
                false, 0, 0, 0, 0, prior.Seq + key + 1
            FROM json_each({envelopes}) CROSS JOIN prior ORDER BY key
            """, token) == count;
    }

    internal override Task<int> InsertInputsAsync(KernelDb db, string tenant, string envelopes, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH inputs AS (
                SELECT key AS Ordinal, json_extract(value, '$.Id') AS Id, json_extract(value, '$.Actor') AS Actor,
                    json_extract(value, '$.Partition') AS Partition, json_extract(value, '$.Sender') AS Sender,
                    json_extract(value, '$.TargetCreation') AS TargetCreation, json_extract(value, '$.Kind') AS Kind,
                    json_extract(value, '$.Header') AS Header
                FROM json_each({envelopes})
            ), prior(Seq) AS MATERIALIZED (SELECT coalesce(max("Seq"), 0) FROM "Messages")
            INSERT INTO "Messages" ("Id","InboxScope","Target","Partition","Kind","Due","Start","Sender","Done","Seen","Attempts","Trial","JobGeneration","Seq")
            SELECT input.Id, {InboxKey.FoundationOccurrenceScope}, b."Actor", b."Partition", input.Kind, 0,
                input.Header, input.Sender, false, 0, 0, 0, 0, prior.Seq + input.Ordinal + 1
            FROM inputs input CROSS JOIN prior
            JOIN "FoundationRootBirths" b ON b."Tenant" = {tenant} AND b."Actor" = input.Actor
                AND b."Partition" = input.Partition AND b."Creation" = input.TargetCreation
            LEFT JOIN "Instances" i ON i."Id" = b."Actor" AND i."Partition" = b."Partition" AND i."FoundationReference" = b."Reference"
            WHERE i."Parent" = input.Sender AND i."FoundationTerminalRevision" IS NULL AND NOT i."Retired"
                OR i."Id" IS NULL AND EXISTS (SELECT 1 FROM "Messages" creator
                    WHERE creator."Id" = b."Creator" AND creator."Target" = b."Actor" AND creator."Partition" = b."Partition"
                        AND creator."Sender" = input.Sender AND creator."InboxScope" = 0 AND NOT creator."Done")
            ORDER BY input.Ordinal
            """, token);
}
