using System.Text.Json.Nodes;

namespace Elsa.Workflows.Engine.Model;

/// <summary>A step that waits until a check opens it with a <see cref="NativeKinds.Resume"/> message. Its result is the value that the check sends.</summary>
internal sealed class Gate : StatefulActivity<JsonNode?, string, JsonNode?>
{
    protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context) =>
        new(Suspend(context.NodeId, TestWf.EventWait(Event(context.NodeId))));

    protected override ValueTask<Transition> ResumeAsync(ResumeContext<string, JsonNode?> context) => new(Complete(context.Trigger));

    /// <summary>The payload of the message that opens the gate at <paramref name="node"/>.</summary>
    public static string Open(string node, JsonNode? value = null) => Json.Write(new ResumeStimulus(Event(node), value));

    private static string Event(string node) => "gate:" + node;
}
