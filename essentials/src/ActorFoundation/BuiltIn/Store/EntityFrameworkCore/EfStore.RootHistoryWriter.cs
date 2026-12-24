using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Kernel.EntityFramework;

// The writer's Playback rows (#6350, owner decision of 2 December). The writer that appends a qualified journal row writes
// its range (EfStore.RootSequencedJournal.cs), then the Playback rows below in the same transaction: the host classifies
// the row's entries, and plain statements number the playable observations against the actor's
// earlier rows. The database parses no JSON.
public sealed partial class EfStore
{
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
    /// outcome) and 6 or 7 (a diagnostic) a frame, a node and a string or no parent. Frame and Parent hold no NUL. Diagnostics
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
            (IsAbsent(parentField) || parentField.ValueKind == JsonValueKind.String && !parentField.GetString()!.Contains('\0'));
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
    private static bool IsActivity(JsonElement value) => IsText(value) && !value.GetString()!.Contains('\0');

    /// <summary>A number written without a fraction or an exponent, within 64 bits.</summary>
    private static bool IsInteger(JsonElement value, out long number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out number);
    }

    /// <summary>
    /// The candidates' Playback rows: each joins its row's range for the actor, sequence, revision and time, takes the next
    /// ordinals after the actor's earlier rows in slot order, and is skipped when the activity already has a row.
    /// <paramref name="candidates"/> is a derived table <c>f</c> with "vPartition", "vPosition", "vSlot", "vActivity",
    /// "vObservation" and "vParent".
    /// </summary>
    /// <remarks>
    /// One statement holds at most one qualified journal row per actor: a batch mutates an actor's row once
    /// (StoreBatchRules), and a qualified row's revision is that row's next one, unique per actor in the sequenced journal.
    /// The ranges (SequencedJournalRanges) rely on the same rule.
    /// </remarks>
    internal static string PlaybackRows(string candidates) => $"""
        INSERT INTO "{PlaybackName}" ("Partition", "Actor", "Position", "Activity", "Ordinal",
            "Sequence", "Revision", "CommitOrdinal", "Observation", "RecordedAt", "Parent")
        SELECT s."Partition", s."Actor", s."Position", f."vActivity",
            COALESCE((SELECT prior."Ordinal" FROM "{PlaybackName}" prior
                WHERE prior."Partition" = s."Partition" AND prior."Actor" = s."Actor" AND prior."Sequence" < s."FirstSequence"
                ORDER BY prior."Sequence" DESC LIMIT 1), -1)
                + ROW_NUMBER() OVER (PARTITION BY s."Partition", s."Actor" ORDER BY f."vSlot"),
            s."FirstSequence" + f."vSlot", s."Revision", f."vSlot", f."vObservation", s."RecordedAt", f."vParent"
        FROM {candidates} JOIN "{SequencedJournalName}" s ON s."Partition" = f."vPartition" AND s."Position" = f."vPosition"
        WHERE NOT EXISTS (SELECT 1 FROM "{PlaybackName}" existing WHERE existing."Partition" = s."Partition"
            AND existing."Actor" = s."Actor" AND existing."Activity" = f."vActivity" AND existing."Sequence" < s."FirstSequence")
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
    /// fixtures that append raw rows). Returns the ranges written: 1 for a
    /// qualified row, 0 otherwise. Each statement reads its rows from one JSON parameter, so its text does not depend on
    /// the row count and a null parent needs no provider type.
    /// </summary>
    internal static async Task<int> WriteRootHistoryAsync(KernelDb db, int partition, long position, string entries, CancellationToken token)
    {
        var statements = WorkflowHistoryStatements.For(db);
        var written = await db.Database.ExecuteSqlRawAsync(statements.JournalRanges(
            statements.JsonRows("r", [("vPartition", "integer"), ("vPosition", "bigint"), ("vCount", "bigint")])),
            [JsonSerializer.Serialize(new object[] { new object[] { partition, position, SequencedJournalEntryCount(entries) } })], token);
        if (written == 0) return written;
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
        return written;
    }
}
