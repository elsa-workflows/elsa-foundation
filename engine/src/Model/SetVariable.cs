using System.Text.Json.Nodes;

namespace Elsa.Workflows.Engine.Model;

// ---- primitives ------------------------------------------------------------------------------------------------------

/// <summary>A variable write is an engine intrinsic: the interpreter applies it, as Elsa 4's Set intrinsic.</summary>
internal sealed class SetVariable : ActivityBase, IIntrinsic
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

/// <summary>The engine key of a named event.</summary>
internal static class EventKey
{
    private const string Prefix = "event:";

    public static string Of(string name) => Prefix + name;

    public static bool Is(string key) => key.StartsWith(Prefix, StringComparison.Ordinal);
}
