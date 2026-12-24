using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using ElsaScript.Native;

namespace ElsaScript.Hosting;

public sealed record ScriptEvent(string Phase, string Name, Location At, int Sequence, string? Detail)
{
    internal const string Prefix = "elsascript.step:";
    public static ScriptEvent? Read(string line)
    {
        if (!line.StartsWith("\"activity:", StringComparison.Ordinal) || !line.Contains(Prefix, StringComparison.Ordinal)) return null;
        var marker = JsonSerializer.Deserialize<string>(line)!.Split(':', 5);
        return marker.Length == 5 && marker[2] == "root" && marker[3] == "elsascript.step"
            ? JsonSerializer.Deserialize<ScriptEvent>(marker[4]) : null;
    }
}

internal sealed record Plan(string Source, string Entry, string[] Parameters, Instruction[] Tape,
    Argument[][] Arguments, FailureOutcome?[] Failures, string[] IterationValues, string[] Imports);

[Activity("ElsaScript.Program"), Elsa.Activities.Version("1.0.0"), ActivityOutcome("Done")]
[ActivityStructure("elsascript.program", "1.0.0", SupportsScopedVariables = true)]
[ActivityChildSlot("Steps", "steps", "Steps", ActivityChildSlotCardinalities.Many)]
public sealed class ScriptProgram : CompositeActivity
{
    [ActivityInput] public JsonElement Arguments { get; set; }
    public override string? IterationOf(JsonElement? state, ChildActivation child) => child.Tag;

    public override void Execute(CompositeContext context)
    {
        var plan = context.Structure<Plan>()!;
        var locals = JsonNode.Parse(Arguments.GetRawText())!.AsObject();
        Resume(context, plan, new Activation { Locals = locals });
    }

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        if (child.Child == "result")
        {
            context.Complete();
            return;
        }
        var state = context.GetState<Activation>()!;
        var plan = context.Structure<Plan>()!;
        // A declared negative outcome is catchable. A real engine incident remains terminal.
        var op = plan.Tape[state.Position - 1];
        if (plan.Failures[op.N] is { } failure && child.Outcome == failure.Outcome)
        {
            Record(context, state, plan, "failed", failure.Code + " · " + failure.Message);
            if (ScriptFrame.Handle(new Sink(context, plan, state), state, new(failure.Code, failure.Message)))
                Resume(context, plan, state);
            return;
        }
        Record(context, state, plan, "completed", child.Outcome);
        state.Stack.Add(child.Result is { } result ? JsonNode.Parse(result.GetRawText()) : null);
        Resume(context, plan, state);
    }

    public override void OnChildFaulted(CompositeContext context, ChildFaulted child)
    {
        var state = context.GetState<Activation>()!;
        var plan = context.Structure<Plan>()!;
        Record(context, state, plan, "failed", child.Fault.Code + " · " + child.Fault.Message);
        context.PropagateChildFault(child);
    }

    private static void Resume(CompositeContext context, Plan plan, Activation state) =>
        new ScriptFrame { Instructions = plan.Tape }.Run(new Sink(context, plan, state), state);

    private static void Record(CompositeContext context, Activation state, Plan plan, string phase, string? detail = null)
    {
        var op = plan.Tape[state.Position - 1];
        var step = new ScriptEvent(phase, op.Name, op.At, state.Sequence, detail);
        context.Record(JsonSerializer.SerializeToElement(ScriptEvent.Prefix + JsonSerializer.Serialize(step)));
    }

    private sealed class Sink(CompositeContext context, Plan plan, Activation activation) : IFrameSink
    {
        public void Complete(JsonNode? result)
        {
            Record(context, activation, plan, "returned");
            context.SetState(activation);
            context.Schedule("result", "output", new Dictionary<string, JsonElement> { ["arg0"] = JsonSerializer.SerializeToElement(result) });
        }

        public void Fault(Kernel.Native.ActivityFault fault) => context.Fault(new(fault.Code, fault.Message));

        public void Schedule(Activation state, Instruction op, string tag, Dictionary<string, JsonNode?> scope)
        {
            var args = scope[Compiler.Local]!.AsObject();
            var variables = new Dictionary<string, JsonElement>();
            foreach (var (i, argument) in plan.Arguments[op.N].Index())
            {
                var value = args["arg" + argument.Index];
                if (argument.Member != null) value = value![argument.Member];
                variables.Add("arg" + i, JsonSerializer.SerializeToElement(value));
            }
            context.SetState(state);
            Record(context, state, plan, "scheduled");
            context.Schedule(context.Children("Steps")[op.N], tag, variables);
        }
    }
}

[Activity("ElsaScript.Delay"), Elsa.Activities.Version("1.0.0"), ActivityOutcome("Done"), WaitsOnTimerOnly]
public sealed class ScriptDelay : StatefulActivity<bool, long, JsonElement?>
{
    [ActivityInput] public long Milliseconds { get; set; }
    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, JsonElement? start) =>
        new(Suspend(Milliseconds, Wait.For(TimeSpan.FromMilliseconds(Milliseconds))));
    protected override ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, long state, JsonElement? payload) =>
        new(Complete(true));
}
