using Microsoft.EntityFrameworkCore;
using System.Text;
using System.Text.Json;

namespace Kernel.EntityFramework;

// The writer's Playback rows (#6350, owner decision of 2 December). The writer that appends a qualified journal row writes
// its range (EfStore.RootSequencedJournal.cs), then the Playback rows below in the same transaction: the host classifies
// the row's entries with the rules the projection trigger applied, and plain statements number them against the actor's
// earlier rows. The database parses no JSON.
public sealed partial class EfStore
{
    /// <summary>An entry that is an activity's first structural outcome in its journal row (its place, the activity, the observation as the engine's projection wrote it, and its parent).</summary>
    internal sealed record PlaybackCandidate(int Partition, long Position, int Slot, string Activity, string Observation, string? Parent);

    /// <summary>A journal row's first entry that claims Native structure and breaks its rules.</summary>
    internal sealed record PlaybackInvalidSlot(int Partition, long Position, int Slot);

    private static readonly long TimestampLow = DateTimeOffset.MinValue.ToUnixTimeMilliseconds();
    private static readonly long TimestampHigh = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();
    private static readonly string[] StructureFields = ["NativeStructure", "Kind", "At", "Frame", "Node", "Parent"];

    /// <summary>
    /// The Playback facts of one journal row, by the rules the projection trigger applied (PlaybackObservations): an array's
    /// elements, or the one value, each at its place. An object whose NativeStructure field is absent is no structure. One
    /// that has it is valid when NativeStructure is the number 1, Kind is a number, At an integral timestamp of at most 16
    /// characters, none of the six fields repeats, and Frame, Node and Parent fit the Kind: 0 none, 1 a frame, 2 to 5 (an
    /// outcome) a frame and a node and a string or no parent. Every other value that has the field is invalid. The first
    /// outcome of each activity is a candidate; the first invalid entry marks the row.
    /// </summary>
    /// <param name="sqlite">SQLite's json reads a number only when it is an integer, and its json_object writes the observation compactly with its own escapes; PostgreSQL's json keeps each value as written.</param>
    internal static (List<PlaybackCandidate> Candidates, PlaybackInvalidSlot? Invalid) ClassifyPlayback(int partition, long position, string entries, bool sqlite)
    {
        var candidates = new List<PlaybackCandidate>();
        PlaybackInvalidSlot? invalid = null;
        using var document = JsonDocument.Parse(entries, new JsonDocumentOptions { MaxDepth = int.MaxValue });
        var cells = document.RootElement.ValueKind == JsonValueKind.Array
            ? document.RootElement.EnumerateArray().ToArray() : [document.RootElement];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var slot = 0; slot < cells.Length; slot++)
        {
            var disposition = Classify(cells[slot], sqlite, out var activity, out var observation, out var parent);
            if (disposition == 2) invalid ??= new(partition, position, slot);
            else if (disposition == 1 && seen.Add(activity!))
                candidates.Add(new(partition, position, slot, activity!, observation!, parent));
        }
        return (candidates, invalid);
    }

    // 0: no structure, or structure that is not an outcome; 1: an outcome; 2: invalid structure.
    private static int Classify(JsonElement cell, bool sqlite, out string? activity, out string? observation, out string? parent)
    {
        (activity, observation, parent) = (null, null, null);
        if (cell.ValueKind != JsonValueKind.Object || !cell.TryGetProperty("NativeStructure", out _)) return 0;
        // A repeated field: the trigger counted each of the six over the object's fields.
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var field in cell.EnumerateObject())
            if (Array.IndexOf(StructureFields, field.Name) >= 0 && !fields.TryAdd(field.Name, field.Value)) return 2;
        var marker = fields["NativeStructure"];
        if (!IsNumber(marker, sqlite) || Lexeme(marker, sqlite) != "1") return 2;
        if (!fields.TryGetValue("Kind", out var kind) || !IsNumber(kind, sqlite)) return 2;
        if (!fields.TryGetValue("At", out var at) || !IsTimestamp(at, sqlite)) return 2;
        bool Absent(string name) => !fields.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null;
        bool Text(string name) => fields.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()!.Length > 0;
        var lexeme = Lexeme(kind, sqlite);
        var outcome = lexeme is "2" or "3" or "4" or "5";
        var shaped = lexeme is "0" or "-0" ? Absent("Frame") && Absent("Node") && Absent("Parent")
            : lexeme == "1" ? Text("Frame") && Absent("Node") && Absent("Parent")
            : outcome && Text("Frame") && Text("Node") && (Absent("Parent") || fields["Parent"].ValueKind == JsonValueKind.String);
        if (!shaped) return 2;
        if (!outcome) return 0;
        activity = fields["Frame"].GetString();
        parent = Absent("Parent") ? null : fields["Parent"].GetString();
        observation = sqlite ? SqliteObservation(fields) : PostgresObservation(fields);
        return 1;
    }

    // PostgreSQL: json_typeof 'number'. SQLite: json_type 'integer', which a number written without fraction or exponent
    // within 64 bits is.
    private static bool IsNumber(JsonElement value, bool sqlite) =>
        value.ValueKind == JsonValueKind.Number && (!sqlite || value.TryGetInt64(out _) && IsIntegerLexeme(value.GetRawText()));

    // PostgreSQL compares the number as written (cell->>'field'); SQLite casts its integer to text.
    private static string Lexeme(JsonElement value, bool sqlite) =>
        sqlite ? value.GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) : value.GetRawText();

    private static bool IsIntegerLexeme(string text) =>
        text.Length > 0 && text.AsSpan(text[0] == '-' ? 1 : 0).IndexOfAnyExcept("0123456789") < 0;

    private static bool IsTimestamp(JsonElement value, bool sqlite)
    {
        if (!IsNumber(value, sqlite)) return false;
        var text = value.GetRawText();
        if (!sqlite && (text.Length > 16 || !IsIntegerLexeme(text) || text.Length > (text[0] == '-' ? 2 : 1) && text[text[0] == '-' ? 1 : 0] == '0'))
            return false;
        return value.TryGetInt64(out var at) && at >= TimestampLow && at <= TimestampHigh;
    }

    // json_build_object('NativeStructure', 1, 'Kind', cell->'Kind', ...)::text: PostgreSQL's spacing, each value as written.
    private static string PostgresObservation(Dictionary<string, JsonElement> fields)
    {
        var text = new StringBuilder("{\"NativeStructure\" : 1");
        foreach (var name in StructureFields.AsSpan(1))
            text.Append(", \"").Append(name).Append("\" : ").Append(fields.TryGetValue(name, out var value) ? value.GetRawText() : "null");
        return text.Append('}').ToString();
    }

    // json_object('NativeStructure', 1, 'Kind', json_extract(cell, '$.Kind'), ...): compact, each value as SQLite writes it.
    private static string SqliteObservation(Dictionary<string, JsonElement> fields)
    {
        var text = new StringBuilder("{\"NativeStructure\":1");
        foreach (var name in StructureFields.AsSpan(1))
        {
            text.Append(",\"").Append(name).Append("\":");
            if (!fields.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null) text.Append("null");
            else if (value.ValueKind == JsonValueKind.Number) text.Append(value.GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture));
            else SqliteString(text, value.GetString()!);
        }
        return text.Append('}').ToString();
    }

    // SQLite's JSON string escapes (json.c, jsonAppendString): the quote, the backslash and control characters; other
    // characters as themselves.
    private static void SqliteString(StringBuilder text, string value)
    {
        text.Append('"');
        foreach (var c in value)
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\b': text.Append("\\b"); break;
                case '\f': text.Append("\\f"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                case < ' ': text.Append("\\u00").Append(((int)c).ToString("x2", System.Globalization.CultureInfo.InvariantCulture)); break;
                default: text.Append(c); break;
            }
        text.Append('"');
    }

    /// <summary>
    /// The candidates' Playback rows: each joins its row's range for the actor, sequence, revision and time, takes the next
    /// ordinals after the actor's earlier rows in slot order, and is skipped when the activity already has a row.
    /// <paramref name="candidates"/> is a derived table <c>f</c> with "vPartition", "vPosition", "vSlot", "vActivity",
    /// "vObservation" and "vParent". <paramref name="bounded"/>: the descendant profile reads earlier rows by sequence.
    /// </summary>
    internal static string PlaybackRows(string candidates, bool bounded) => $"""
        INSERT INTO "{PlaybackName}" ("Partition", "Actor", "Position", "Activity", "Ordinal",
            "Sequence", "Revision", "CommitOrdinal", "Observation", "RecordedAt", "Parent")
        SELECT s."Partition", s."Actor", s."Position", f."vActivity",
            COALESCE((SELECT prior."Ordinal" FROM "{PlaybackName}" prior
                WHERE prior."Partition" = s."Partition" AND prior."Actor" = s."Actor"{(bounded ? """ AND prior."Sequence" < s."FirstSequence" """ : "")}
                ORDER BY prior."{(bounded ? "Sequence" : "Ordinal")}" DESC LIMIT 1), -1)
                + ROW_NUMBER() OVER (PARTITION BY s."Partition", s."Actor" ORDER BY f."vSlot"),
            s."FirstSequence" + f."vSlot", s."Revision", f."vSlot", f."vObservation", s."RecordedAt", f."vParent"
        FROM {candidates} JOIN "{SequencedJournalName}" s ON s."Partition" = f."vPartition" AND s."Position" = f."vPosition"
        WHERE NOT EXISTS (SELECT 1 FROM "{PlaybackName}" existing WHERE existing."Partition" = s."Partition"
            AND existing."Actor" = s."Actor" AND existing."Activity" = f."vActivity"{(bounded ? """ AND existing."Sequence" < s."FirstSequence" """ : "")})
        """;

    /// <summary>The marks of rows with an invalid entry: <paramref name="invalid"/> is a derived table <c>i</c> with "vPartition", "vPosition" and "vSlot".</summary>
    internal static string PlaybackInvalidMarks(string invalid) => $"""
        INSERT INTO "{PlaybackInvalidName}" ("Partition", "Actor", "Position", "Sequence")
        SELECT s."Partition", s."Actor", s."Position", s."FirstSequence" + i."vSlot"
        FROM {invalid} JOIN "{SequencedJournalName}" s ON s."Partition" = i."vPartition" AND s."Position" = i."vPosition"
        """;

    /// <summary>
    /// The scope memberships of the Playback rows just written at the positions of <paramref name="candidates"/> (as in
    /// <see cref="PlaybackRows"/>): each row's path through its parents, using only earlier rows of the actor (a later
    /// parent arrival cannot complete an older window), at most 255 deep. A path that does not reach a root marks the row
    /// unknown with a self row only.
    /// </summary>
    internal static string PlaybackScopeRowsFromWriter(string candidates) => $"""
        INSERT INTO "{PlaybackScopesName}" ("Partition", "Actor", "Scope", "Activity", "Ordinal", "Sequence", "Known")
        WITH RECURSIVE ancestry ("Partition", "Actor", "FirstSequence", "Activity", "Sequence", "Scope", "AncestorSequence", "Parent", "Depth") AS (
            SELECT p."Partition", p."Actor", s."FirstSequence", p."Activity", p."Sequence", p."Activity", p."Sequence", p."Parent", 0
            FROM (SELECT DISTINCT f."vPartition", f."vPosition" FROM {candidates}) q
            JOIN "{SequencedJournalName}" s ON s."Partition" = q."vPartition" AND s."Position" = q."vPosition"
            JOIN "{PlaybackName}" p ON p."Partition" = s."Partition" AND p."Actor" = s."Actor" AND p."Position" = s."Position"
            UNION ALL
            SELECT a."Partition", a."Actor", a."FirstSequence", a."Activity", a."Sequence", parent."Activity", parent."Sequence", parent."Parent", a."Depth" + 1
            FROM ancestry a JOIN "{PlaybackName}" parent ON parent."Partition" = a."Partition"
                AND parent."Actor" = a."Actor" AND parent."Activity" = a."Parent" AND parent."Sequence" < a."AncestorSequence"
            WHERE a."Depth" < 255
        ), verified AS (
            SELECT "Partition", "Actor", "Activity", MAX(CASE WHEN "Parent" IS NULL THEN 1 ELSE 0 END) AS "Known"
            FROM ancestry GROUP BY "Partition", "Actor", "Activity"
        )
        SELECT a."Partition", a."Actor", a."Scope", a."Activity",
            COALESCE((SELECT prior."Ordinal" FROM "{PlaybackScopesName}" prior
                WHERE prior."Partition" = a."Partition" AND prior."Actor" = a."Actor" AND prior."Scope" = a."Scope"
                    AND prior."Sequence" < a."FirstSequence"
                ORDER BY prior."Sequence" DESC LIMIT 1), -1) +
                ROW_NUMBER() OVER (PARTITION BY a."Partition", a."Actor", a."Scope" ORDER BY a."Sequence") AS "Ordinal",
            a."Sequence", v."Known"
        FROM ancestry a JOIN verified v ON v."Partition" = a."Partition" AND v."Actor" = a."Actor" AND v."Activity" = a."Activity"
        WHERE v."Known" = 1 OR a."Depth" = 0
        """;

    /// <summary>
    /// The range and the Playback rows of one journal row just appended through EF's connection (inline promotion, and
    /// fixtures that append raw rows), on a profile with the sequenced journal. Returns the ranges written: 1 for a
    /// qualified row, 0 otherwise.
    /// </summary>
    internal static async Task<int> WriteRootHistoryAsync(KernelDb db, int partition, long position, string entries, CancellationToken token)
    {
        if (!db.UsesRootSequencedJournal) return 0;
        var sqlite = !db.Database.IsNpgsql();
        var args = new List<object?>();
        var written = await db.Database.ExecuteSqlRawAsync(SequencedJournalRanges(
            Values("r", ["vPartition", "vPosition", "vCount"], [[partition, position, SequencedJournalEntryCount(entries)]], sqlite, args), sqlite),
            args!, token);
        if (written == 0 || !db.UsesRootPlayback) return written;
        var (candidates, invalid) = ClassifyPlayback(partition, position, entries, sqlite);
        if (candidates.Count != 0)
        {
            args = [];
            object?[][] rows = [.. candidates.Select(row => new object?[] { row.Partition, row.Position, row.Slot, row.Activity, row.Observation, row.Parent })];
            string[] columns = ["vPartition", "vPosition", "vSlot", "vActivity", "vObservation", "vParent"];
            await db.Database.ExecuteSqlRawAsync(PlaybackRows(Values("f", columns, rows, sqlite, args), db.UsesRootPlaybackDescendants), args!, token);
            if (db.UsesRootPlaybackDescendants)
            {
                args = [];
                await db.Database.ExecuteSqlRawAsync(PlaybackScopeRowsFromWriter(Values("f", columns, rows, sqlite, args)), args!, token);
            }
        }
        if (invalid is not null)
        {
            args = [];
            await db.Database.ExecuteSqlRawAsync(PlaybackInvalidMarks(Values("i", ["vPartition", "vPosition", "vSlot"],
                [[invalid.Partition, invalid.Position, invalid.Slot]], sqlite, args)), args!, token);
        }
        return written;

        // A VALUES derived table over EF raw parameters ({n}), its columns named; SQLite names VALUES columns column1, ...
        static string Values(string alias, string[] columns, object?[][] rows, bool sqlite, List<object?> args)
        {
            var list = string.Join(", ", rows.Select(row => "(" + string.Join(", ", row.Select(value =>
            {
                args.Add(value ?? DBNull.Value);
                return "{" + (args.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
            })) + ")"));
            return sqlite
                ? $"(SELECT {string.Join(", ", columns.Select((name, i) => $"column{i + 1} AS \"{name}\""))} FROM (VALUES {list})) {alias}"
                : $"(VALUES {list}) AS {alias}({string.Join(", ", columns.Select(name => $"\"{name}\""))})";
        }
    }
}
