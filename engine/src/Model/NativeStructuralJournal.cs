using System.Text.Json;

namespace Elsa.Workflows.Engine.Model;

internal enum NativeJournalKind
{
    Turn = 0, Scheduled = 1, Started = 2, Completed = 3, Faulted = 4, Cancelled = 5,
    /// <summary>An incident the frame's fault raised under the workflow's incident strategy (#6727), with the fault's code and message.</summary>
    Incident = 6,
    /// <summary>A warning the frame's step raised (#6795), with its code, message, severity and details; it never carries a value.</summary>
    Warning = 7,
    /// <summary>An operator retried the held frame, with the frame that runs it again and the reason the operator gave.</summary>
    Retried = 8
}

// Model-owned object records have a distinct wire shape. CompositeContext.Record can contribute only strings.
internal sealed record NativeStructuralJournal(int NativeStructure, NativeJournalKind Kind, long At, string? Frame, string? Node, string? Parent)
{
    /// <summary>The completed activity's selected names, in selection order. Null means no selection was recorded.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? OutcomeNames { get; init; }

    /// <summary>An incident's fault code; absent on every other kind.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; init; }

    /// <summary>An incident's fault message; absent on every other kind.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; init; }

    /// <summary>An incident left open rather than blocking: the run goes on, or its activity waits for a retry; absent on every other record.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Open { get; init; }

    /// <summary>A warning's severity, Information or Warning; absent on every other kind.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Severity { get; init; }

    /// <summary>A warning's structured details, such as the variable or input it names; absent on every other kind.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? Details { get; init; }

    /// <summary>The frame that runs a retried frame again; absent on every other kind.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Successor { get; init; }

    /// <summary>The operator's reason for a retry; absent on every other kind.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init; }

    // A malformed optional receipt cannot invalidate an otherwise readable lifecycle record.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? WorkflowStateReceipt { get; init; }

    /// <summary>When a host started a background activity that ended (Unix ms); absent on every other record.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? StartedAt { get; init; }

    private const int Version = 1;

    internal static string IncidentId(string frame, int ordinal) => $"{frame}:incident:{ordinal}";

    internal static NativeStructuralJournal Create(NativeJournalKind kind, long at, string? frame = null, string? node = null,
        string? parent = null) => new(Version, kind, at, frame, node, parent);

    // A true result identifies our wire shape. A null decoded record means the marked entry is invalid or unsupported.
    internal static bool Read(JsonElement entry, out NativeStructuralJournal? record)
    {
        record = null;
        if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty(nameof(NativeStructure), out var version))
            return false;

        if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var value) || value != Version ||
            !entry.TryGetProperty(nameof(Kind), out var kind) || kind.ValueKind != JsonValueKind.Number ||
            !entry.TryGetProperty(nameof(At), out var at) || at.ValueKind != JsonValueKind.Number ||
            !at.TryGetInt64(out var milliseconds) || milliseconds < DateTimeOffset.MinValue.ToUnixTimeMilliseconds() ||
            milliseconds > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            return true;

        try
        {
            var decoded = entry.Deserialize<NativeStructuralJournal>();
            record = decoded?.Kind switch
            {
                NativeJournalKind.Turn when decoded.Frame is null && decoded.Node is null && decoded.Parent is null => decoded,
                NativeJournalKind.Scheduled when !string.IsNullOrEmpty(decoded.Frame) && decoded.Node is null && decoded.Parent is null => decoded,
                NativeJournalKind.Started or NativeJournalKind.Completed or NativeJournalKind.Faulted or NativeJournalKind.Cancelled
                    when !string.IsNullOrEmpty(decoded.Frame) && !string.IsNullOrEmpty(decoded.Node) && decoded.Code is null && decoded.Message is null && !decoded.Open &&
                        decoded.Severity is null && decoded.Details is null => decoded,
                NativeJournalKind.Incident when !string.IsNullOrEmpty(decoded.Frame) && !string.IsNullOrEmpty(decoded.Node) && !string.IsNullOrEmpty(decoded.Code) => decoded,
                NativeJournalKind.Warning when !string.IsNullOrEmpty(decoded.Frame) && !string.IsNullOrEmpty(decoded.Node) && !string.IsNullOrEmpty(decoded.Code) &&
                    decoded.Message is not null && decoded.Severity is "Information" or "Warning" && !decoded.Open => decoded,
                NativeJournalKind.Retried when !string.IsNullOrEmpty(decoded.Frame) && !string.IsNullOrEmpty(decoded.Node) &&
                    !string.IsNullOrEmpty(decoded.Successor) && !string.IsNullOrEmpty(decoded.Reason) => decoded,
                _ => null
            };
        }
        catch (JsonException)
        {
            // The marker is present even when its contents cannot be decoded.
        }
        return true;
    }
}
