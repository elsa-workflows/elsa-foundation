using Elsa.Primitives.Models;
using System.Text.Json.Nodes;

namespace Kernel.Native;

[EffectFree]
public sealed class WriteLine : Activity
{
    /// <summary>The fallback writer for standalone and prototype models without configured console output.</summary>
    public static TextWriter? Out { get; set; }

    [Input] public string? Text { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context)
    {
        (context.ConsoleOutput ?? Out)?.WriteLine(Text);
        return new(Complete());
    }
}

/// <summary>
/// The old core's WriteLines: each line on its own, in order, where <see cref="WriteLine"/> writes. Null or empty writes
/// nothing. A line is a string, or a number or Boolean written as its JSON text, and null is an empty line, as the old
/// core's list writes it; anything else faults.
/// </summary>
public sealed class WriteLines : Activity
{
    [Input] public JsonNode? Lines { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context)
    {
        if (Lines is null) return new(Complete());
        if (Lines is not JsonArray lines || lines.Any(line => line is not (null or JsonValue)))
            return new(Fault("writelines.lines.invalid", "WriteLines takes a list of strings, numbers or Booleans."));
        var text = lines.Select(line => line is null ? "" : line.GetValueKind() == System.Text.Json.JsonValueKind.String ? line.GetValue<string>() : line.ToJsonString()).ToList();
        var output = context.ConsoleOutput ?? WriteLine.Out;
        foreach (var line in text) output?.WriteLine(line);
        return new(Complete());
    }
}

/// <summary>
/// Ends the nearest enclosing loop (For, ForEach, While, Do): it completes with the Break outcome, and Sequence, If,
/// Switch and Flowchart pass that outcome up to the loop, as on the old core. Outside a loop it ends what passes it up.
/// </summary>
public sealed class Break : Activity
{
    public const string Outcome = "Break";

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) => new(Complete(Outcome));
}

/// <summary>
/// The old core's Fault: a deliberate fault with the authored code and message, blank ones taking the defaults, and the
/// optional category and fault type recorded with it as authored.
/// </summary>
public sealed class Fault : Activity
{
    public const string DefaultCode = "workflow.fault";
    public const string DefaultMessage = "The workflow faulted.";

    [Input] public string? Code { get; set; }
    [Input] public string? Message { get; set; }
    [Input] public string? Category { get; set; }
    [Input] public string? FaultType { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) =>
        new(new Transition(TransitionKind.Fault, Fault: new ActivityFault(Coalesce(Code, DefaultCode), Coalesce(Message, DefaultMessage))
        {
            Category = Category,
            FaultType = FaultType,
        }));

    private static string Coalesce(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}

/// <summary>The old core's Inline: its result is its <see cref="Expression"/>'s value, evaluated as any input is.</summary>
public sealed class Inline : Activity<JsonNode?>
{
    [Input] public JsonNode? Expression { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) => new(Complete(Expression));
}

/// <summary>A side effect that is not safe to replay: a call to a partner that is not idempotent. The host performs it.</summary>
[External]
public sealed class SendNotification : Activity
{
    [Input] public string? Message { get; set; }
    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) => new(Complete());
}

/// <summary>Slow external work. Background: it runs as the kernel's background job, so the instance still takes a cancel or a timer meanwhile.</summary>
public sealed class CallService : Activity<string>
{
    [Input] public string Service { get; set; } = "";
    [Input] public long Milliseconds { get; set; }

    protected override async ValueTask<Transition> ExecuteAsync(ActivityContext context)
    {
        if (Milliseconds > 0) await Task.Delay(TimeSpan.FromMilliseconds(Milliseconds), context.CancellationToken);
        return Complete($"answer of {Service}");
    }
}

public static partial class TestWf
{
    public static Node Notify(string id, Binding message) => Wf.Node<SendNotification>(id, ("Message", message));
    public static Node Call(string id, Binding service, long milliseconds = 0) =>
        AsBackground(Wf.Node<CallService>(id, ("Service", service), ("Milliseconds", milliseconds)));

    public static Node AsBackground(Node node, string? timeoutInput = null, long defaultTimeoutMilliseconds = 0, string? timeoutOutcome = null)
    {
        node.BackgroundPlacement = new(timeoutInput, defaultTimeoutMilliseconds, timeoutOutcome);
        return node;
    }

    /// <summary>The timeout rule the kernel host gives the model.</summary>
    public static TimeSpan? ReadTimeout(JsonNode value) =>
        BoundedTimeout.TryParse(value, BoundedTimeout.OneDay, out var timeout) ? timeout : null;
}
