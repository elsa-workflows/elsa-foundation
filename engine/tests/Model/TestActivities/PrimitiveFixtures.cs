using Elsa.Primitives.Models;
using System.Text.Json.Nodes;

namespace Elsa.Workflows.Engine.Model;

internal sealed class WriteLine : Activity
{
    /// <summary>Where <see cref="WriteLine"/> and <see cref="WriteLines"/> write.</summary>
    public static TextWriter? Out { get; set; }

    [Input] public string? Text { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(TestContext context)
    {
        Out?.WriteLine(Text);
        return new(Complete());
    }
}

/// <summary>
/// The old core's WriteLines: each line on its own, in order, where <see cref="WriteLine"/> writes. Null or empty writes
/// nothing. A line is a string, or a number or Boolean written as its JSON text, and null is an empty line, as the old
/// core's list writes it; anything else faults.
/// </summary>
internal sealed class WriteLines : Activity
{
    [Input] public JsonNode? Lines { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(TestContext context)
    {
        if (Lines is null) return new(Complete());
        if (Lines is not JsonArray lines || lines.Any(line => line is not (null or JsonValue)))
            return new(Fault("writelines.lines.invalid", "WriteLines takes a list of strings, numbers or Booleans."));
        var text = lines.Select(line => line is null ? "" : line.GetValueKind() == System.Text.Json.JsonValueKind.String ? line.GetValue<string>() : line.ToJsonString()).ToList();
        var output = WriteLine.Out;
        foreach (var line in text) output?.WriteLine(line);
        return new(Complete());
    }
}

/// <summary>
/// Ends the nearest enclosing loop (For, ForEach, While, Do): it completes with the Break outcome, and Sequence, If,
/// Switch and Flowchart pass that outcome up to the loop, as on the old core. Outside a loop it ends what passes it up.
/// </summary>
internal sealed class Break : Activity
{
    public const string Outcome = "Break";

    protected override ValueTask<Transition> ExecuteAsync(TestContext context) => new(Complete(Outcome));
}

/// <summary>
/// The old core's Fault: a deliberate fault with the authored code and message, blank ones taking the defaults, and the
/// optional category and fault type recorded with it as authored.
/// </summary>
internal sealed class Fault : Activity
{
    public const string DefaultCode = "workflow.fault";
    public const string DefaultMessage = "The workflow faulted.";

    [Input] public string? Code { get; set; }
    [Input] public string? Message { get; set; }
    [Input] public string? Category { get; set; }
    [Input] public string? FaultType { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(TestContext context) =>
        new(new Transition(TransitionKind.Fault, Fault: new ActivityFault(Coalesce(Code, DefaultCode), Coalesce(Message, DefaultMessage))
        {
            Category = Category,
            FaultType = FaultType,
        }));

    private static string Coalesce(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}

/// <summary>The old core's Inline: its result is its <see cref="Expression"/>'s value, evaluated as any input is.</summary>
internal sealed class Inline : Activity<JsonNode?>
{
    [Input] public JsonNode? Expression { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(TestContext context) => new(Complete(Expression));
}

/// <summary>A side effect that is not safe to replay: a call to a partner that is not idempotent. The host performs it.</summary>
[External]
internal sealed class SendNotification : Activity
{
    [Input] public string? Message { get; set; }
    protected override ValueTask<Transition> ExecuteAsync(TestContext context) => new(Complete());
}

/// <summary>Slow external work. Background: it runs as the engine's background job, so the instance still takes a cancel or a timer meanwhile.</summary>
internal sealed class CallService : Activity<string>
{
    [Input] public string Service { get; set; } = "";
    [Input] public long Milliseconds { get; set; }

    protected override async ValueTask<Transition> ExecuteAsync(TestContext context)
    {
        if (Milliseconds > 0) await Task.Delay(TimeSpan.FromMilliseconds(Milliseconds), context.CancellationToken);
        return Complete($"answer of {Service}");
    }
}

internal static partial class TestWf
{
    public static Node Notify(string id, Binding message) => Node<SendNotification>(id, ("Message", message));
    public static Node Call(string id, Binding service, long milliseconds = 0) =>
        Job<CallService>(id, null, ("Service", service), ("Milliseconds", milliseconds));

    /// <summary>The timeout rule the engine host gives the model.</summary>
    public static TimeSpan? ReadTimeout(JsonNode value) =>
        BoundedTimeout.TryParse(value, BoundedTimeout.OneDay, out var timeout) ? timeout : null;
}
