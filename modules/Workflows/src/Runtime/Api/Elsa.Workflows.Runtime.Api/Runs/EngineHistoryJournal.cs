using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Runtime.Api;

/// <summary>Projects only the structural activity vocabulary committed by the Native model, including authored Flowchart.</summary>
internal static class EngineHistoryJournal
{
    internal const string Policy = "engine-activity-journal-v1";
    private static readonly IReadOnlyDictionary<NativeJournalKind, string> EventNames = new Dictionary<NativeJournalKind, string>
    {
        [NativeJournalKind.Started] = "ActivityStarted",
        [NativeJournalKind.Completed] = "ActivityCompleted",
        [NativeJournalKind.Faulted] = "ActivityFaulted",
        [NativeJournalKind.Cancelled] = "ActivityCancelled"
    }.ToFrozenDictionary();

    internal static IReadOnlyList<string> SupportedKinds { get; } = EventNames.Values.Order(StringComparer.Ordinal).ToArray();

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

        var commit = RuntimeHistoryIdentity.CreateId(run, Policy, revision.ToString(CultureInfo.InvariantCulture));
        var position = sequence.ToString(CultureInfo.InvariantCulture);
        var eventId = $"{position}:{RuntimeHistoryIdentity.CreateId(commit, name, position)}";
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        if (record is { Kind: NativeJournalKind.Completed, OutcomeNames: { } names })
        {
            // History metadata is bounded. Activity inspection reads the complete array from the journal.
            var encoded = JsonSerializer.Serialize(names);
            if (encoded.Length <= 2048) metadata["history.outcomeNames"] = encoded;
        }
        return new(eventId, run, sequence, name, DateTimeOffset.FromUnixTimeMilliseconds(record.At),
            DateTimeOffset.FromUnixTimeMilliseconds(recordedAt), record.Frame!, record.Node!, record.Parent, commit, ordinal, metadata);
    }

    internal static bool Matches(RuntimeHistoryQuery query, RuntimeHistoryEventView item) =>
        (query.ActivityExecutionId is null || query.ActivityExecutionId == item.ActivityExecutionId ||
            query.IncludeDescendants && query.ActivityExecutionId == item.ParentActivityExecutionId) &&
        (query.Name is null || query.Name == item.Name) &&
        (string.IsNullOrEmpty(query.Search) || item.Name.Contains(query.Search, StringComparison.OrdinalIgnoreCase) ||
            item.ActivityExecutionId.Contains(query.Search, StringComparison.OrdinalIgnoreCase) ||
            item.ExecutableNodeId.Contains(query.Search, StringComparison.OrdinalIgnoreCase));
}
