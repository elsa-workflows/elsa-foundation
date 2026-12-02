using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

// The writer's actor list and workflow history rows on PostgreSQL (#6350, owner decision of 2 December). On a profile with
// the sequenced journal, every statement that changes a root's checkpoint row (reference, revision, header, status, terminal
// marks, Park metadata, retirement) is followed in its transaction by one statement that projects that row: the list row
// from the Instances row, with its Type and Labels from the host when the header changed, and the history row when the
// revision advanced. No trigger on Instances projects either table, and the database parses no header.
public sealed partial class EfStore
{
    /// <summary>Whether the writer, and no trigger, keeps the actor list and workflow history of this PostgreSQL profile.</summary>
    internal static bool WritesRootList(KernelDb db) => db.Database.IsNpgsql() && db.UsesRootSequencedJournal;

    /// <summary>
    /// A header's Type and Labels as the list stores and the readers compare them: its Model and Labels values (the last of a
    /// repeated name, as jsonb keeps), with NUL and backslash escaped as <see cref="EncodeListFilter"/> does, for a jsonb cast.
    /// A header that is not a JSON object with both is refused, as the list's NOT NULL columns refused the projector's nulls.
    /// </summary>
    internal static (string Type, string Labels) RootListFilter(string header)
    {
        try
        {
            using var document = JsonDocument.Parse(header, new JsonDocumentOptions { MaxDepth = int.MaxValue });
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Model", out var model) &&
                root.TryGetProperty("Labels", out var labels))
                return (EncodeListFilter(model.GetRawText()), EncodeListFilter(labels.GetRawText()));
        }
        catch (JsonException error) { throw new StoreFormatException("A root header is not valid JSON.", error); }
        throw new StoreFormatException("A root header has no Model or Labels for the actor list.");
    }

    /// <summary>
    /// The statement that projects the checkpoint rows of the actors in <paramref name="actors"/>, a derived table <c>w</c>
    /// with "vId", "vType" and "vLabels" (text, null when the statement did not change the header). The list row follows the
    /// Instances row (deleted once retired); Type and Labels are replaced only when given. The history row takes the revision
    /// and its time (the terminal time at the terminal revision, the clock otherwise) when the revision advanced.
    /// </summary>
    internal static string RootListRows(KernelDb db, string actors)
    {
        var projection = ActorListProjection.Of(db);
        // The Park metadata the list carries on this profile, each as its Instances expression.
        var park = new List<(string Name, string Value)>();
        if (projection.Park)
            park.AddRange([("\"ParkAt\"", "i.\"FoundationParkAt\""), ("\"ParkFault\"", "CASE WHEN i.\"FoundationParkAt\" IS NULL THEN NULL ELSE i.\"Fault\" END")]);
        if (projection.ParkRevision) park.Add(("\"ParkRevision\"", "i.\"FoundationParkRevision\""));
        if (projection.ParkResolution) park.Add(("\"ParkResolution\"", ParkResolutionSql("i").Trim()));
        var parkValues = string.Concat(park.Select(column => $", {column.Value} AS {column.Name}"));
        var parkColumns = string.Concat(park.Select(column => $", {column.Name}"));
        var parkSource = string.Concat(park.Select(column => $", s.{column.Name}"));
        var kept = string.Concat(park.Select(column => $", {column.Name} = excluded.{column.Name}"));
        var oldPark = string.Concat(park.Select(column => $", l.{column.Name}"));
        var newPark = string.Concat(park.Select(column => $", excluded.{column.Name}"));
        return $"""
            WITH source AS MATERIALIZED (
                SELECT i."Id", i."Partition", i."FoundationTenant" AS "Tenant", i."FoundationReference" AS "Reference", i."Status",
                    i."FoundationTerminalAt" AS "EndedAt", i."FoundationTerminalRevision" AS "TerminalRevision", i."FoundationHeader" AS "Header",
                    i."Revision", i."Retired", w."vType"::jsonb AS "Type", w."vLabels"::jsonb AS "Labels"{parkValues}
                FROM {actors} JOIN "Instances" i ON i."Id" = w."vId"
                WHERE i."FoundationReference" IS NOT NULL
            ), retired AS (
                DELETE FROM "FoundationActorList" l USING source s
                WHERE s."Retired" AND l."Tenant" = s."Tenant" AND l."Reference" = s."Reference"
            ), listed AS (
                INSERT INTO "FoundationActorList" AS l ("Tenant", "Reference", "Status", "EndedAt", "TerminalRevision", "Header", "Type", "Labels"{parkColumns})
                SELECT s."Tenant", s."Reference", s."Status", s."EndedAt", s."TerminalRevision", s."Header",
                    COALESCE(s."Type", stored."Type"), COALESCE(s."Labels", stored."Labels"){parkSource}
                FROM source s LEFT JOIN "FoundationActorList" stored ON stored."Tenant" = s."Tenant" AND stored."Reference" = s."Reference"
                WHERE NOT s."Retired"
                ON CONFLICT ("Tenant", "Reference") DO UPDATE SET "Status" = excluded."Status", "EndedAt" = excluded."EndedAt",
                    "TerminalRevision" = excluded."TerminalRevision", "Header" = excluded."Header", "Type" = excluded."Type",
                    "Labels" = excluded."Labels"{kept}
                WHERE (l."Status", l."EndedAt", l."TerminalRevision", l."Header", l."Type", l."Labels"{oldPark}) IS DISTINCT FROM
                    (excluded."Status", excluded."EndedAt", excluded."TerminalRevision", excluded."Header", excluded."Type", excluded."Labels"{newPark})
            )
            INSERT INTO "FoundationWorkflowHistory" AS h ("Tenant", "Reference", "Revision", "UpdatedAt")
            SELECT s."Tenant", s."Reference", s."Revision", CASE WHEN s."TerminalRevision" = s."Revision" THEN s."EndedAt"
                ELSE floor(extract(epoch from clock_timestamp()) * 1000)::bigint END
            FROM source s JOIN "FoundationRootBirths" b ON b."Tenant" = s."Tenant" AND b."Reference" = s."Reference"
                AND b."Actor" = s."Id" AND b."Partition" = s."Partition" AND b."Creation" = 1
            WHERE NOT s."Retired" AND s."Revision" > 0
            ON CONFLICT ("Tenant", "Reference") DO UPDATE SET "Revision" = excluded."Revision", "UpdatedAt" = excluded."UpdatedAt"
            WHERE h."Revision" < excluded."Revision"
            """;
    }

    /// <summary>
    /// Projects one root's checkpoint row through EF's connection after a statement changed it. <paramref name="header"/> is
    /// the header the statement wrote, or null when it left the header as it was.
    /// </summary>
    internal static async Task WriteRootListAsync(KernelDb db, string actor, string? header, CancellationToken token)
    {
        if (!WritesRootList(db)) return;
        var (type, labels) = header is null ? ((string?)null, (string?)null) : RootListFilter(header);
        var rows = JsonSerializer.Serialize(new object?[] { new object?[] { actor, type, labels } });
        await db.Database.ExecuteSqlRawAsync(RootListRows(db, """
            (SELECT j.value ->> 0 AS "vId", j.value ->> 1 AS "vType", j.value ->> 2 AS "vLabels" FROM json_array_elements({0}::json) AS j(value)) w
            """), [rows], token);
    }
}

internal static class RootListSqlExtensions
{
    /// <summary>Applies <paramref name="map"/> to the text, for install templates that are rendered in one expression.</summary>
    internal static string Pipe(this string text, Func<string, string> map) => map(text);
}
