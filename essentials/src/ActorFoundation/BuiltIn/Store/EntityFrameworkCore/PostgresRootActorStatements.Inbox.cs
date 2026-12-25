using Kernel.Foundation.Hosting;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootActorStatements
{
    internal override async Task<RootInboxPage> ReadInboxAsync(KernelDb db, string tenant, string reference, long afterSeq,
        string afterOccurrence, int limit, CancellationToken cancellationToken)
    {
        var expected = db.RequiredFormat;
        FormattableString query = $"""
            WITH marker AS (
                SELECT "StoreSchema", "MessageProtocol", "JournalCodec" FROM "elsa_engine_store_version" WHERE "Id" = {StoreVersionEntity.MarkerId}
            ), page AS (
                SELECT m."Seq", m."Id" AS "Occurrence", m."Kind",
                    CASE WHEN octet_length(m."Start") <= {MaxRootInboxHeaderBytes} THEN m."Start" END AS "Header",
                    m."Due", m."Attempts", m."KeptBy",
                    (octet_length(m."Id")::bigint + octet_length(m."Kind") + coalesce(octet_length(m."Start"), 0)
                        + coalesce(octet_length(m."Payload"), 0)) AS "Size",
                    m."ReplyTo" IS NOT NULL AS "HasReply",
                    (m."JobGeneration" = 0 AND m."Sender" IS NULL AND m."KeepUntil" IS NOT NULL
                        AND (NOT (m."Id" >= 'operator/' AND m."Id" < 'operator0') OR m."Payload" IS NULL)
                        AND (m."ReplyTo" IS NULL OR (
                            (CASE WHEN right(m."ReplyTo", 6) = '|early' THEN left(m."ReplyTo", -6)
                                ELSE m."ReplyTo" END) ~ '^[^|]+[|][^|]+[|].+$'
                            AND reply.deadline ~ '^[+]?[0-9]+$' AND normalized.digits <> ''
                            AND (length(normalized.digits) < 19 OR length(normalized.digits) = 19 AND
                                 normalized.digits COLLATE "C" <= '9223372036854775807')
                            AND (NOT (m."Id" >= 'operator/' AND m."Id" < 'operator0') OR right(m."ReplyTo", 6) <> '|early')
                        ))) AS "SupportedShape"
                FROM "elsa_engine_root" b JOIN "elsa_engine_actor" i
                    ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                    AND i."Reference" = b."Reference" AND i."Tenant" = b."Tenant"
                CROSS JOIN LATERAL (
                    /*pending*/
                    UNION ALL
                    /*consumed*/
                    UNION ALL
                    /*arrived*/
                ) m
                CROSS JOIN LATERAL (
                    SELECT btrim(split_part(m."ReplyTo", '|', 2), ' ' || chr(9) || chr(10) || chr(11) || chr(12) || chr(13)) AS deadline
                ) reply
                CROSS JOIN LATERAL (SELECT ltrim(reply.deadline, '+0') AS digits) normalized
                WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND b."Creation" = 1 AND NOT i."Retired"
                    AND EXISTS (SELECT 1 FROM marker WHERE "StoreSchema" = {expected.StoreSchema}
                        AND "MessageProtocol" = {expected.MessageProtocol} AND "JournalCodec" = {expected.JournalCodec})
                ORDER BY m."Seq", m."Id" LIMIT {limit}
            )
            SELECT floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "AsOf",
                marker."StoreSchema", marker."MessageProtocol", marker."JournalCodec", page.*
            FROM (VALUES (1)) stamp(id) LEFT JOIN page ON true LEFT JOIN marker ON true
            ORDER BY page."Seq", page."Occurrence"
            """;
        // Pending rows and each kind of kept row have an index of their own, so each gives a bounded page in order.
        var sql = query.Format.Replace("/*pending*/", Rows("NOT r.\"Done\""), StringComparison.Ordinal)
            .Replace("/*consumed*/", Rows(Kept(ParkKeepReason.Consumed)), StringComparison.Ordinal)
            .Replace("/*arrived*/", Rows(Kept(ParkKeepReason.Arrived)), StringComparison.Ordinal);
        var sampled = await db.Database.SqlQuery<InboxProjection>(
            FormattableStringFactory.Create(sql, [.. query.GetArguments(), afterSeq, afterOccurrence, limit]))
            .ToListAsync(cancellationToken);

        var first = sampled[0];
        RequireSnapshotFormat(db, first.StoreSchema, first.MessageProtocol, first.JournalCodec);

        return new(sampled.Where(row => row.Seq.HasValue).Select(Project).ToArray(), first.AsOf);

        string Rows(string state) => $$"""
            (SELECT r.* FROM "elsa_engine_message" r
                WHERE r."Partition" = b."Partition" AND r."Target" = b."Actor" AND r."InboxScope" = -4 AND r."EventMatch" IS NULL
                    AND {{state}} AND NOT {{RootChildNoticePredicate("r")}}
                    AND (r."Seq", r."Id") > ({{{query.ArgumentCount}}}, {{{query.ArgumentCount + 1}}})
                ORDER BY r."Seq", r."Id" LIMIT {{{query.ArgumentCount + 2}}})
            """;

        static string Kept(ParkKeepReason reason) =>
            $"""r."Done" AND r."KeptBy" = {(short)reason} AND i."ParkAt" IS NOT NULL""";

        RootInboxEntry Project(InboxProjection row)
        {
            if (row.SupportedShape != true || row is not { Seq: > 0, Occurrence: { } occurrence, Kind: { } kind, Header: { } header,
                    Due: { } due, Attempts: { } attempts, Size: { } size, HasReply: { } hasReply })
                throw new StoreFormatException("The root inbox has an unsupported occurrence.");
            var (id, publicKind, publicDue) = occurrence.StartsWith(PostgresRootAdmission.OperatorOccurrencePrefix, StringComparison.Ordinal)
                ? PostgresRootAdmission.InspectOperatorHeader(header, reference, occurrence, kind, due, hasReply)
                : PostgresRootAdmission.InspectDirectHeader(header, reference, occurrence, kind, due, hasReply);
            return new(row.Seq.Value, occurrence, id, publicKind, publicDue, attempts, size, row.KeptBy is { } reason ? (ParkKeepReason)reason : null);
        }
    }
}
