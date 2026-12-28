using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Workflows.Engine.Model;

internal sealed partial class NativeState
{
    // Null represents a checkpoint written before this child began recording terminal metadata.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal ChildTerminalReceipt? ChildIncidents { get; set; }
}

internal sealed class ChildTerminalReceipt
{
    internal const int MaximumIncidentIds = 32;

    [JsonRequired] public int IncidentCount { get; set; }
    [JsonRequired] public List<string> IncidentIds { get; init; } = [];
    [JsonIgnore]
    public bool IncidentsTruncated => IncidentCount > IncidentIds.Count;

    internal void Record(string frameId)
    {
        // A terminally faulted activity activation records one incident. Retries take a new frame.
        var id = NativeStructuralJournal.IncidentId(frameId, ordinal: 1);
        var index = IncidentIds.BinarySearch(id, StringComparer.Ordinal);
        if (index >= 0) return;
        IncidentCount = checked(IncidentCount + 1);
        if (~index >= MaximumIncidentIds) return;
        IncidentIds.Insert(~index, id);
        if (IncidentIds.Count > MaximumIncidentIds) IncidentIds.RemoveAt(IncidentIds.Count - 1);
    }

    internal static ChildTerminalReceipt? Read(string? wire)
    {
        if (wire is null) return null;
        try
        {
            var receipt = JsonSerializer.Deserialize<ChildTerminalReceipt>(wire);
            return receipt is { IncidentCount: >= 0, IncidentIds: { } ids } &&
                ids.Count == Math.Min(receipt.IncidentCount, MaximumIncidentIds) &&
                ids.All(IsIncidentId) && ids.SequenceEqual(ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), StringComparer.Ordinal)
                ? receipt
                : null;
        }
        catch (JsonException) { return null; }

        static bool IsIncidentId(string id) =>
            id is { Length: > 12 and <= 32 } && id[0] == 'f' && id.EndsWith(":incident:1", StringComparison.Ordinal) &&
            id.AsSpan(1, id.Length - 12).IndexOfAnyExceptInRange('0', '9') < 0;
    }
}
