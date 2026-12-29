using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Runtime.Api;

/// <summary>Projects the structural activity vocabulary committed by the Native model, including authored Flowchart, and the cancellation of a run.</summary>
internal static class EngineHistoryJournal
{
    internal const string Policy = "engine-activity-journal-v1";
    private const string RunCancelled = "RunCancelled";
    private static readonly IReadOnlyDictionary<NativeJournalKind, string> EventNames = new Dictionary<NativeJournalKind, string>
    {
        [NativeJournalKind.Started] = "ActivityStarted",
        [NativeJournalKind.Completed] = "ActivityCompleted",
        [NativeJournalKind.Faulted] = "ActivityFaulted",
        [NativeJournalKind.Cancelled] = "ActivityCancelled"
    }.ToFrozenDictionary();

    internal static IReadOnlyList<string> SupportedKinds { get; } = EventNames.Values.Append(RunCancelled).Order(StringComparer.Ordinal).ToArray();

    /// <summary>The journal sequence an event ID starts with, so one event is found without scanning the run's history.</summary>
    internal static long? SequenceOf(string historyEventId) =>
        long.TryParse(historyEventId.AsSpan(0, Math.Max(0, historyEventId.IndexOf(':'))), NumberStyles.None,
            CultureInfo.InvariantCulture, out var sequence) && sequence > 0 ? sequence : null;

    internal static RuntimeHistoryEventView? Project(string run, long sequence, long revision, int ordinal, string entry, long recordedAt)
    {
        using var document = JsonDocument.Parse(entry);
        if (!NativeStructuralJournal.Read(document.RootElement, out var record)) return null;
        if (record is null) throw new JsonException("The Native structural journal record could not be decoded.");
        if (!EventNames.TryGetValue(record.Kind, out var name)) return null;

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        if (record is { Kind: NativeJournalKind.Completed, OutcomeNames: { } names })
        {
            // History metadata is bounded. Activity inspection reads the complete array from the journal.
            var encoded = JsonSerializer.Serialize(names);
            if (encoded.Length <= 2048) metadata["history.outcomeNames"] = encoded;
        }
        return Event(run, sequence, revision, ordinal, name, record.At, recordedAt, metadata) with
        {
            ActivityExecutionId = record.Frame, ExecutableNodeId = record.Node, ParentActivityExecutionId = record.Parent
        };
    }

    /// <summary>
    /// The cancellation of a run, when <paramref name="entry"/> is the one that ended it. An operator can cancel a run without its
    /// activities taking part, so this can be the only entry that tells why they stopped.
    /// </summary>
    internal static RuntimeHistoryEventView? ProjectCancellation(string run, SequencedJournalEntry entry, long cancelledAt)
    {
        using var document = JsonDocument.Parse(entry.Entry!);
        return EndsRun(document.RootElement)
            ? Event(run, entry.Sequence, entry.Revision, entry.CommitOrdinal, RunCancelled, cancelledAt, entry.RecordedAt,
                new Dictionary<string, string>())
            : null;
    }

    // A turn ends a run with "end". An operator ends a parked run, which takes no turn, with a "terminated" outcome or disposition.
    private static bool EndsRun(JsonElement entry) => entry.ValueKind switch
    {
        JsonValueKind.String => entry.ValueEquals("end"),
        JsonValueKind.Object => IsTerminated(entry, "Outcome") || IsTerminated(entry, "Disposition"),
        _ => false
    };

    private static bool IsTerminated(JsonElement entry, string property) =>
        entry.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && value.ValueEquals("terminated");

    private static RuntimeHistoryEventView Event(string run, long sequence, long revision, int ordinal, string name, long at,
        long recordedAt, IReadOnlyDictionary<string, string> metadata)
    {
        var commit = RuntimeHistoryIdentity.CreateId(run, Policy, revision.ToString(CultureInfo.InvariantCulture));
        var position = sequence.ToString(CultureInfo.InvariantCulture);
        var eventId = $"{position}:{RuntimeHistoryIdentity.CreateId(commit, name, position)}";
        return new(eventId, run, sequence, name, DateTimeOffset.FromUnixTimeMilliseconds(at),
            DateTimeOffset.FromUnixTimeMilliseconds(recordedAt), null, null, null, commit, ordinal, metadata);
    }

    /// <summary>Whether the event is in the query. An event of the run is in any activity scope here: whether it concerns the activity needs the rest of the journal.</summary>
    internal static bool Matches(RuntimeHistoryQuery query, RuntimeHistoryEventView item) =>
        (query.ActivityExecutionId is null || item.ActivityExecutionId is null || query.ActivityExecutionId == item.ActivityExecutionId ||
            query.IncludeDescendants && query.ActivityExecutionId == item.ParentActivityExecutionId) &&
        (query.Name is null || query.Name == item.Name) &&
        (string.IsNullOrEmpty(query.Search) || item.Name.Contains(query.Search, StringComparison.OrdinalIgnoreCase) ||
            item.ActivityExecutionId?.Contains(query.Search, StringComparison.OrdinalIgnoreCase) == true ||
            item.ExecutableNodeId?.Contains(query.Search, StringComparison.OrdinalIgnoreCase) == true);
}
