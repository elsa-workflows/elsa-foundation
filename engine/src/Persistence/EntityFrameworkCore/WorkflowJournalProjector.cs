using System.Text.Json;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Classifies workflow observations without access to the store or its transaction.</summary>
internal sealed class WorkflowJournalProjector : IActorJournalProjector
{
    /// <summary>An entry that is an activity's first structural outcome in its journal row: its place, the activity, the observation and its parent.</summary>
    internal sealed record PlaybackCandidate(int Slot, string Activity, string Observation, string? Parent);

    /// <summary>A journal row's first entry that claims Native structure and breaks its rules.</summary>
    internal sealed record PlaybackInvalidSlot(int Slot);

    private enum PlaybackEntry { Ignored, Outcome, Invalid }

    private static readonly long TimestampLow = DateTimeOffset.MinValue.ToUnixTimeMilliseconds();
    private static readonly long TimestampHigh = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();
    private static readonly string[] StructureFields = ["NativeStructure", "Kind", "At", "Frame", "Node", "Parent"];
    private static readonly string[] DiagnosticFields = ["Code", "Message", "Open", "Severity", "Details"];
    private static readonly string[] RetryFields = ["Successor", "Reason"];

    /// <summary>
    /// The Playback facts of one journal row: an array's elements, or the one value, each at its place. An object without a
    /// NativeStructure field is no structure. One that has it is valid when NativeStructure is 1, Kind is an integer, At is a
    /// timestamp, none of the six fields repeats, and Frame, Node and Parent fit the Kind: 0 none, 1 a frame, 2 to 5 (an
    /// outcome), 6 or 7 (a diagnostic) and 8 (a retry) a frame, a node and a string or no parent. Frame and Parent fit a key and hold
    /// no NUL. Diagnostics and retries must also have their known shape. Only the first outcome of each activity is a candidate. The first invalid entry marks the row.
    /// </summary>
    public void Project(ActorJournalRow journal, IActorRowStager rows)
    {
        var marked = false;
        using var document = JsonDocument.Parse(journal.Entries, new JsonDocumentOptions { MaxDepth = int.MaxValue });
        var cells = document.RootElement.ValueKind == JsonValueKind.Array
            ? document.RootElement.EnumerateArray().ToArray() : [document.RootElement];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var slot = 0; slot < cells.Length; slot++)
        {
            var entry = Classify(cells[slot], out var activity, out var observation, out var parent);
            if (entry == PlaybackEntry.Invalid && !marked)
            {
                rows.Stage(new PlaybackInvalidSlot(slot));
                marked = true;
            }
            else if (entry == PlaybackEntry.Outcome && seen.Add(activity!))
                rows.Stage(new PlaybackCandidate(slot, activity!, observation!, parent));
        }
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
            8 => HasActivity() && HasRetryShape(cell),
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

    private static bool HasRetryShape(JsonElement cell) =>
        TryReadFields(cell, RetryFields, out var fields) && IsActivity(fields.GetValueOrDefault("Successor")) && IsText(fields.GetValueOrDefault("Reason"));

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
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: <= KeyLength.Activity } id && !id.Contains('\0');

    /// <summary>A number written without a fraction or an exponent, within 64 bits.</summary>
    private static bool IsInteger(JsonElement value, out long number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out number);
    }
}
