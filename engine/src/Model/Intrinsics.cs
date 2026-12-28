using System.Text.Json.Nodes;

namespace Elsa.Workflows.Engine.Model;

// The engine intrinsics the palette always offers besides Set Variable (owner decision of 25 November: all four run).
// Like SetVariable they execute nothing themselves: the model applies them (Burst.Intrinsics).

/// <summary>The labels the model sets on the instance (filterable through ActorQuery.Labels).</summary>
internal static class NativeLabels
{
    /// <summary>What Set Correlation Id set.</summary>
    public const string CorrelationId = "correlationId";

    /// <summary>What Set Instance Name set.</summary>
    public const string InstanceName = "instanceName";

    /// <summary>
    /// Present, with the value <see cref="Yes"/>, while a faulted activity of a running instance waits for a person to retry it.
    /// Only running instances keep it up to date, so read it together with that status.
    /// </summary>
    public const string AwaitsRetry = "awaitsRetry";
    public const string Yes = "yes";

    /// <summary>The most UTF-8 bytes a host holds in one label value (the workflow actor's limit).</summary>
    public const int MaxValueBytes = 1_024;

    /// <summary>Whether a host can hold the value as a label: it is short enough, and it is valid text.</summary>
    internal static bool Fits(string value) =>
        System.Text.Encoding.UTF8.GetByteCount(value) <= MaxValueBytes &&
        System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(value)) == value;
}

/// <summary>
/// The old core's Set Output: a named output of the workflow, which ends with its outputs as one object; inside a
/// GraphActivity's body, an output of that boundary which it declares and maps no binding to. The name is a literal.
/// </summary>
internal sealed class SetOutput : ActivityBase
{
    [Input] public string Name { get; set; } = "";
    [Input] public JsonNode? Value { get; set; }
}

/// <summary>The old core's Set Correlation Id: the instance's correlation id, a string, or null to clear it.</summary>
internal sealed class SetCorrelationId : ActivityBase
{
    [Input] public JsonNode? Value { get; set; }
}

/// <summary>The old core's Set Instance Name: the instance's display name, a string, or null to clear it.</summary>
internal sealed class SetInstanceName : ActivityBase
{
    [Input] public JsonNode? Value { get; set; }
}

/// <summary>
/// The old core's Finish: the workflow completes now, with the named outcome, ending whatever else still runs. The outcome
/// is a literal name or an expression's value (spec 1248 FR-006): a non-empty name, a list of one such name, or null for
/// Done. Any other value faults this node (<see cref="OutcomeInvalidFaultCode"/>).
/// </summary>
internal sealed class Finish : ActivityBase
{
    public const string OutcomeInvalidFaultCode = "finish.outcome.invalid";

    /// <summary>The outcome a null value finishes with.</summary>
    public const string Done = "Done";

    [Input] public JsonNode? Outcome { get; set; }

    /// <summary>The one outcome <paramref name="value"/> names, or null when it names none.</summary>
    public static string? OutcomeOf(JsonNode? value) => value switch
    {
        null => Done,
        JsonValue text when text.GetValueKind() == System.Text.Json.JsonValueKind.String && text.GetValue<string>() is { Length: > 0 } name => name,
        // An Elsa 3 outcome is a collection, so a script often returns one name in a list; that list names one outcome.
        JsonArray { Count: 1 } list when list[0] is JsonValue only && only.GetValueKind() == System.Text.Json.JsonValueKind.String && only.GetValue<string>() is { Length: > 0 } listed => listed,
        _ => null,
    };
}
