using System.Text.Json.Nodes;

namespace Kernel.Native;

// ---- primitives ------------------------------------------------------------------------------------------------------

/// <summary>A variable write is an engine intrinsic: the interpreter applies it, as Elsa 4's Set intrinsic.</summary>
public sealed class SetVariable : ActivityBase, IIntrinsic
{
    [Input] public string Name { get; set; } = "";
    [Input] public JsonNode? Value { get; set; }
}

/// <summary>
/// What a correlated publish sends to the workflows that start on the event. They listen on this second key beside the
/// event's own, because a publish on the event's own key would also resume its uncorrelated waits (spec 1259).
/// </summary>
internal sealed record CorrelatedEventStart(string CorrelationId, JsonNode? Payload)
{
    private const string Prefix = "event-start:";

    /// <summary>The second key of a start on <paramref name="eventKey"/>. The hash keeps it within the length limit of any key.</summary>
    public static string Key(string eventKey) =>
        Prefix + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(eventKey)));

    public static bool IsKey(string key) => key.StartsWith(Prefix, StringComparison.Ordinal);
}

/// <summary>How an event's correlation id becomes a kernel key (spec 1259).</summary>
internal static class EventCorrelation
{
    private const string Prefix = "event:";

    /// <summary>The key every Event wait, Event start and uncorrelated publish of <paramref name="name"/> uses.</summary>
    public static string Key(string name) => Prefix + name;

    public static bool IsEventKey(string key) => key.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// The key of a correlated publish and of the waits that hold its correlation id. Name and id are hashed together,
    /// the name prefixed by its length so no two pairs read alike, so the key has one fixed length whatever the name. It
    /// does not start with <c>event:</c>, so Event starts and the standalone event relay never hear it.
    /// </summary>
    public static string Key(string name, string correlationId) =>
        "event-correlation:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(FormattableString.Invariant($"{name.Length}:{name}{correlationId}"))));
}
