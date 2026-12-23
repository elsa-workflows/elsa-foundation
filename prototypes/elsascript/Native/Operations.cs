using System.Text.Json;
using System.Text.Json.Nodes;
using Kernel.Native;

namespace ElsaScript.Native;

public sealed record Request(string Frame, string Node, string Operation, JsonObject Arguments)
{
    public const string Prefix = "elsascript.request:";
    public JsonNode? this[int index] => Arguments["arg" + index];
    public string Text(int index) => this[index]!.GetValue<string>();
}

/// <summary>Example binding for out-of-process activities. The turn host owns delivery and authorization.</summary>
public sealed class Operation : CompositeActivity, ISignalledComposite
{
    [Input] public string Name { get; set; } = "";
    [Input] public JsonObject Arguments { get; set; } = [];

    public static Node Bind(string id, string name, IReadOnlyList<Binding> inputs) =>
        Wf.Node<Operation>(id, (nameof(Name), Binding.Literal(name)), (nameof(Arguments), Binding.Var(Compiler.Local)));

    protected override void Execute(CompositeContext context)
    {
        context.SetState(true);
        var request = new Request(context.FrameId, context.Node.Id, Name, Arguments);
        context.Record(Request.Prefix + JsonSerializer.Serialize(request));
    }

    protected override void OnChildCompleted(CompositeContext context, ChildCompleted child) =>
        throw new InvalidOperationException("An operation has no children.");
    public bool CanAccept(CompositeContext context) => true;

    public void Accept(CompositeContext context, string messageId, CompositeSignal signal)
    {
        if (signal.Name == "failed")
            context.Fault(JsonSerializer.Deserialize<ActivityFault>(signal.Value!)!);
        else if (signal.Name == "completed")
            context.Complete(result: JsonNode.Parse(signal.Value!));
        else
            throw new InvalidOperationException("Unknown operation response.");
    }
}

public sealed class Delay : StatefulActivity<Unit, bool, JsonNode?>
{
    [Input] public long Milliseconds { get; set; }
    protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context) =>
        new(Milliseconds == 0 ? Complete(default) : Suspend(true, new TimerTrigger(Milliseconds)));
    protected override ValueTask<Transition> ResumeAsync(ResumeContext<bool, JsonNode?> context) => new(Complete(default));
}
