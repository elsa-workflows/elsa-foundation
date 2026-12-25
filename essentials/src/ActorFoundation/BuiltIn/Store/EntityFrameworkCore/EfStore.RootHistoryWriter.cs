using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Kernel.EntityFramework;

// The writer's Playback rows (#6350, owner decision of 2 December). The writer appends a journal row with its sequence
// numbers (JournalRows), then the Playback rows below in the same transaction: the host
// classifies the row's entries, and plain statements number the playable observations against the actor's earlier rows.
// The database parses no JSON.
public sealed partial class EfStore
{
    private const string PlaybackName = "elsa_engine_playback_activity";
    private const string PlaybackInvalidName = "elsa_engine_playback_gap";
    private const string PlaybackScopesName = "elsa_engine_playback_scope";

    /// <summary>The scope that lists the activities whose path to the root is unknown. No activity has this name.</summary>
    internal const string UnknownScope = "";

    /// <summary>An entry that is an activity's first structural outcome in its journal row: its place, the activity, the observation and its parent.</summary>
    internal sealed record PlaybackCandidate(int Partition, long Position, int Slot, string Activity, string Observation, string? Parent);

    /// <summary>A journal row's first entry that claims Native structure and breaks its rules.</summary>
    internal sealed record PlaybackInvalidSlot(int Partition, long Position, int Slot);

    private enum PlaybackEntry { Ignored, Outcome, Invalid }

    private static readonly long TimestampLow = DateTimeOffset.MinValue.ToUnixTimeMilliseconds();
    private static readonly long TimestampHigh = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();
    private static readonly string[] StructureFields = ["NativeStructure", "Kind", "At", "Frame", "Node", "Parent"];
    private static readonly string[] DiagnosticFields = ["Code", "Message", "Open", "Severity", "Details"];

    /// <summary>
    /// The Playback facts of one journal row: an array's elements, or the one value, each at its place. An object without a
    /// NativeStructure field is no structure. One that has it is valid when NativeStructure is 1, Kind is an integer, At is a
    /// timestamp, none of the six fields repeats, and Frame, Node and Parent fit the Kind: 0 none, 1 a frame, 2 to 5 (an
    /// outcome) and 6 or 7 (a diagnostic) a frame, a node and a string or no parent. Frame and Parent fit a key and hold no NUL. Diagnostics
    /// must also have their known shape. Only the first outcome of each activity is a candidate. The first invalid entry marks the row.
    /// </summary>
    internal static (List<PlaybackCandidate> Candidates, PlaybackInvalidSlot? Invalid) ClassifyPlayback(int partition, long position, string entries)
    {
        var candidates = new List<PlaybackCandidate>();
        PlaybackInvalidSlot? invalid = null;
        using var document = JsonDocument.Parse(entries, new JsonDocumentOptions { MaxDepth = int.MaxValue });
        var cells = document.RootElement.ValueKind == JsonValueKind.Array
            ? document.RootElement.EnumerateArray().ToArray() : [document.RootElement];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var slot = 0; slot < cells.Length; slot++)
        {
            var entry = Classify(cells[slot], out var activity, out var observation, out var parent);
            if (entry == PlaybackEntry.Invalid) invalid ??= new(partition, position, slot);
            else if (entry == PlaybackEntry.Outcome && seen.Add(activity!))
                candidates.Add(new(partition, position, slot, activity!, observation!, parent));
        }
        return (candidates, invalid);
    }

    private static PlaybackEntry Classify(JsonElement cell, out string? activity, out string? observation, out string? parent)
    {
        (activity, observation, parent) = (null, null, null);
        if (cell.ValueKind != JsonValueKind.Object || !cell.TryGetProperty("NativeStructure", out _)) return PlaybackEntry.Ignored;
        if (!TryReadFields(cell, StructureFields, out var fields)) return PlaybackEntry.Invalid;
        if (!IsInteger(fields["NativeStructure"], out var version) || version != 1 ||
            !IsInteger(fields.GetValueOrDefault("Kind"), out var kind) ||
            !IsInteger(fields.GetValueOrDefault("At"), out var at) || at < TimestampLow || at > TimestampHigh)
            return PlaybackEntry.Invalid;
        var (frame, node, parentField) = (fields.GetValueOrDefault("Frame"), fields.GetValueOrDefault("Node"), fields.GetValueOrDefault("Parent"));
        bool HasActivity() => IsActivity(frame) && IsText(node) &&
            (IsAbsent(parentField) || FitsKey(parentField));
        var outcome = kind is >= 2 and <= 5;
        var shaped = kind switch
        {
            0 => IsAbsent(frame) && IsAbsent(node) && IsAbsent(parentField),
            1 => IsActivity(frame) && IsAbsent(node) && IsAbsent(parentField),
            6 or 7 => HasActivity() && HasDiagnosticShape(cell, warning: kind == 7),
            _ => outcome && HasActivity()
        };
        if (!shaped) return PlaybackEntry.Invalid;
        if (!outcome) return PlaybackEntry.Ignored;
        activity = frame.GetString();
        parent = IsAbsent(parentField) ? null : parentField.GetString();
        observation = $$"""{"NativeStructure":1,"Kind":{{kind}},"At":{{at}},"Frame":{{frame.GetRawText()}},"Node":{{node.GetRawText()}},"Parent":{{(parent is null ? "null" : parentField.GetRawText())}}}""";
        return PlaybackEntry.Outcome;
    }

    // The Native journal's incident and warning shapes. Read them for classification alone. Their fields never enter
    // a playback observation, even if the diagnostic names the frame's first visible occurrence.
    private static bool HasDiagnosticShape(JsonElement cell, bool warning)
    {
        if (!TryReadFields(cell, DiagnosticFields, out var fields) || !IsText(fields.GetValueOrDefault("Code"))) return false;
        var message = fields.GetValueOrDefault("Message");
        var severity = fields.GetValueOrDefault("Severity");
        var open = fields.GetValueOrDefault("Open").ValueKind;
        var details = fields.GetValueOrDefault("Details");
        if (!IsOptionalText(message) || !IsOptionalText(severity) ||
            open is not (JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False)) return false;
        if (!IsAbsent(details) &&
            (details.ValueKind != JsonValueKind.Object || details.EnumerateObject().Any(item => !IsOptionalText(item.Value))))
            return false;

        return !warning || message.ValueKind == JsonValueKind.String && open != JsonValueKind.True &&
            severity.ValueKind == JsonValueKind.String && severity.GetString() is "Information" or "Warning";
    }

    /// <summary>The named fields of an object. False when one of them repeats.</summary>
    private static bool TryReadFields(JsonElement cell, string[] names, out Dictionary<string, JsonElement> fields)
    {
        fields = new(StringComparer.Ordinal);
        foreach (var field in cell.EnumerateObject())
            if (names.Contains(field.Name) && !fields.TryAdd(field.Name, field.Value)) return false;
        return true;
    }

    private static bool IsAbsent(JsonElement value) => value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null;

    private static bool IsOptionalText(JsonElement value) => IsAbsent(value) || value.ValueKind == JsonValueKind.String;

    private static bool IsText(JsonElement value) => value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 };

    /// <summary>A nonempty string without a NUL. An activity gets a column of its own, and PostgreSQL text cannot hold a NUL.</summary>
    private static bool IsActivity(JsonElement value) => IsText(value) && FitsKey(value);

    private static bool FitsKey(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: <= FoundationMetadataLimits.ActivityIdLength } id && !id.Contains('\0');

    /// <summary>A number written without a fraction or an exponent, within 64 bits.</summary>
    private static bool IsInteger(JsonElement value, out long number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out number);
    }

    /// <summary>
    /// The candidates' Playback rows: each joins its journal row for the actor, sequence, revision and time, takes the next
    /// ordinals after the actor's earlier rows in slot order, and is skipped when the activity already has a row.
    /// <paramref name="candidates"/> is a derived table <c>f</c> with "vPartition", "vPosition", "vSlot", "vActivity",
    /// "vObservation" and "vParent".
    /// </summary>
    internal static string PlaybackRows(string candidates) => $"""
        INSERT INTO "{PlaybackName}" ("Partition", "Actor", "Activity", "Ordinal",
            "Sequence", "Revision", "CommitOrdinal", "Observation", "RecordedAt", "Parent")
        SELECT j."Partition", j."Actor", f."vActivity",
            COALESCE((SELECT prior."Ordinal" FROM "{PlaybackName}" prior
                WHERE prior."Partition" = j."Partition" AND prior."Actor" = j."Actor" AND prior."Sequence" < j."FirstSequence"
                ORDER BY prior."Sequence" DESC LIMIT 1), -1)
                + ROW_NUMBER() OVER (PARTITION BY j."Partition", j."Actor" ORDER BY f."vSlot"),
            j."FirstSequence" + f."vSlot", j."Revision", f."vSlot", f."vObservation", j."RecordedAt", f."vParent"
        FROM {candidates} JOIN "elsa_engine_journal" j ON j."Partition" = f."vPartition" AND j."Position" = f."vPosition"
        WHERE NOT EXISTS (SELECT 1 FROM "{PlaybackName}" existing WHERE existing."Partition" = j."Partition"
            AND existing."Actor" = j."Actor" AND existing."Activity" = f."vActivity" AND existing."Sequence" < j."FirstSequence")
        """;

    /// <summary>The marks of rows with an invalid entry: <paramref name="invalid"/> is a derived table <c>i</c> with "vPartition", "vPosition" and "vSlot".</summary>
    internal static string PlaybackInvalidMarks(string invalid) => $"""
        INSERT INTO "{PlaybackInvalidName}" ("Partition", "Actor", "Sequence")
        SELECT j."Partition", j."Actor", j."FirstSequence" + i."vSlot"
        FROM {invalid} JOIN "elsa_engine_journal" j ON j."Partition" = i."vPartition" AND j."Position" = i."vPosition"
        """;

    /// <summary>
    /// The scope memberships of the Playback rows just written at the positions of <paramref name="candidates"/> (as in
    /// <see cref="PlaybackRows"/>): one for every composite activity on each row's path through its parents, using only
    /// earlier rows of the actor (a later parent arrival cannot complete an older window), at most 255 deep. A path that does
    /// not reach a root gives one row in <see cref="UnknownScope"/>. Ordinals start at 1: the composite activity itself,
    /// which has no row, is the first of its scope.
    /// </summary>
    internal static string PlaybackScopeRowsFromWriter(string candidates) => $"""
        INSERT INTO "{PlaybackScopesName}" ("Partition", "Actor", "Scope", "Sequence", "Ordinal")
        WITH RECURSIVE ancestry ("Partition", "Actor", "FirstSequence", "Sequence", "Scope", "AncestorSequence", "Parent", "Depth") AS (
            SELECT p."Partition", p."Actor", j."FirstSequence", p."Sequence", p."Activity", p."Sequence", p."Parent", 0
            FROM (SELECT DISTINCT f."vPartition", f."vPosition" FROM {candidates}) q
            JOIN "elsa_engine_journal" j ON j."Partition" = q."vPartition" AND j."Position" = q."vPosition"
            JOIN "{PlaybackName}" p ON p."Partition" = j."Partition" AND p."Actor" = j."Actor"
                AND p."Sequence" BETWEEN j."FirstSequence" AND j."LastSequence"
            UNION ALL
            SELECT a."Partition", a."Actor", a."FirstSequence", a."Sequence", parent."Activity", parent."Sequence", parent."Parent", a."Depth" + 1
            FROM ancestry a JOIN "{PlaybackName}" parent ON parent."Partition" = a."Partition"
                AND parent."Actor" = a."Actor" AND parent."Activity" = a."Parent" AND parent."Sequence" < a."AncestorSequence"
            WHERE a."Depth" < 255
        ), verified AS (
            SELECT "Partition", "Actor", "Sequence", MAX(CASE WHEN "Parent" IS NULL THEN 1 ELSE 0 END) AS "Known"
            FROM ancestry GROUP BY "Partition", "Actor", "Sequence"
        ), member AS (
            SELECT a."Partition", a."Actor", a."FirstSequence", a."Sequence", CASE WHEN v."Known" = 1 THEN a."Scope" ELSE '{UnknownScope}' END AS "Scope"
            FROM ancestry a JOIN verified v ON v."Partition" = a."Partition" AND v."Actor" = a."Actor" AND v."Sequence" = a."Sequence"
            WHERE v."Known" = 1 AND a."Depth" > 0 OR v."Known" = 0 AND a."Depth" = 0
        )
        SELECT m."Partition", m."Actor", m."Scope", m."Sequence",
            COALESCE((SELECT prior."Ordinal" FROM "{PlaybackScopesName}" prior
                WHERE prior."Partition" = m."Partition" AND prior."Actor" = m."Actor" AND prior."Scope" = m."Scope"
                    AND prior."Sequence" < m."FirstSequence"
                ORDER BY prior."Sequence" DESC LIMIT 1), 0) +
                ROW_NUMBER() OVER (PARTITION BY m."Partition", m."Actor", m."Scope" ORDER BY m."Sequence")
        FROM member m
        """;

    /// <summary>
    /// Appends one journal row of a run and its Playback rows through EF's connection (inline promotion, and fixtures that
    /// append raw rows). Each statement reads its rows from one JSON parameter, so its text does not depend on the row count
    /// and a null parent needs no provider type.
    /// </summary>
    internal static async Task AppendRunJournalAsync(KernelDb db, int partition, long position, string actor, long revision, string entries,
        CancellationToken token)
    {
        var statements = JournalStatements.For(db);
        await db.Database.ExecuteSqlRawAsync(JournalRows(statements.JsonRows("r", [("vPartition", "integer"), ("vPosition", "bigint"),
            ("vActor", "text"), ("vRevision", "bigint"), ("vEntries", "text"), ("vCount", "bigint"), ("vBytes", "bigint")]), statements.Clock),
            [JsonSerializer.Serialize(new object[] { new object[] { partition, position, actor, revision, entries,
                SequencedJournalEntryCount(entries), JournalBytes(entries) } })], token);
        var (candidates, invalid) = ClassifyPlayback(partition, position, entries);
        if (candidates.Count != 0)
        {
            var rows = JsonSerializer.Serialize(candidates.Select(row => new object?[] { row.Partition, row.Position, row.Slot, row.Activity, row.Observation, row.Parent }));
            (string, string)[] columns = [("vPartition", "integer"), ("vPosition", "bigint"), ("vSlot", "integer"), ("vActivity", "text"),
                ("vObservation", "text"), ("vParent", "text")];
            await db.Database.ExecuteSqlRawAsync(PlaybackRows(statements.JsonRows("f", columns)), [rows], token);
            await db.Database.ExecuteSqlRawAsync(PlaybackScopeRowsFromWriter(statements.JsonRows("f", columns)), [rows], token);
        }
        if (invalid is not null)
            await db.Database.ExecuteSqlRawAsync(PlaybackInvalidMarks(statements.JsonRows("i", [("vPartition", "integer"), ("vPosition", "bigint"), ("vSlot", "integer")])),
                [JsonSerializer.Serialize(new object[] { new object[] { invalid.Partition, invalid.Position, invalid.Slot } })], token);
    }

    /// <summary>
    /// Appends the journal rows of <paramref name="rows"/>, a derived table <c>r</c> with "vPartition", "vPosition",
    /// "vActor", "vRevision", "vEntries", "vCount" (<see cref="SequencedJournalEntryCount"/>) and "vBytes". A row's entries
    /// take the actor's next sequence numbers. A statement holds at most one row of an actor: a batch changes an actor once
    /// (StoreBatchRules).
    /// </summary>
    internal static string JournalRows(string rows, string clock) => $"""
        INSERT INTO "elsa_engine_journal" ("Partition", "Position", "Actor", "Revision", "Entries",
            "FirstSequence", "LastSequence", "EntryBytes", "RecordedAt")
        SELECT a."vPartition", a."vPosition", a."vActor", a."vRevision", a."vEntries", a."Last" + 1, a."Last" + a."vCount", a."vBytes", {clock}
        FROM (
            SELECT r.*, coalesce((SELECT prior."LastSequence" FROM "elsa_engine_journal" prior
                WHERE prior."Partition" = r."vPartition" AND prior."Actor" = r."vActor" AND prior."LastSequence" IS NOT NULL
                ORDER BY prior."LastSequence" DESC LIMIT 1), 0) AS "Last"
            FROM {rows}
        ) a
        ORDER BY a."vPartition", a."vPosition"
        """;

    /// <summary>The entries a journal row holds in the sequenced journal: a JSON array's length, at least one; one for any other value.</summary>
    /// <remarks>Nesting is not limited (the databases' own json accepted any depth); invalid JSON is refused as a store format error.</remarks>
    internal static long SequencedJournalEntryCount(string entries)
    {
        try { return Count(); }
        catch (JsonException error) { throw new StoreFormatException("A journal row holds invalid JSON.", error); }

        long Count()
        {
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(entries), new JsonReaderOptions { MaxDepth = int.MaxValue });
            if (!reader.Read()) throw new StoreFormatException("A journal row holds no JSON value.");
            if (reader.TokenType != JsonTokenType.StartArray)
            {
                reader.Skip();
                if (reader.Read()) throw new StoreFormatException("A journal row holds more than one JSON value.");
                return 1;
            }
            var count = 0L;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                count++;
                reader.Skip();
            }
            if (reader.TokenType != JsonTokenType.EndArray || reader.Read()) throw new StoreFormatException("A journal row holds invalid JSON.");
            return Math.Max(count, 1);
        }
    }

    /// <summary>The size of a journal row's entries in UTF-8, as the databases store them.</summary>
    internal static long JournalBytes(string entries) => System.Text.Encoding.UTF8.GetByteCount(entries);
}
