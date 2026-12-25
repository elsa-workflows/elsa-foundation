using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using ElsaScript.Native;
using ElsaScript.Activities;

namespace ElsaScript.Hosting;

/// <summary>Optional application projection of a safe, non-secret reference to include in the run journal.</summary>
public delegate string? ScriptRunReference(string entry, JsonElement arguments);

public sealed record ScriptEvent(string Phase, string Name, Location At, int Sequence, string? Detail, string? Reference = null)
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
    Argument[][] Arguments, FailureOutcome?[] Failures, ActivityPin[] Pins, string[] IterationValues, string[] Imports);

[Activity("ElsaScript.Program"), Elsa.Activities.Version("1.0.0"), ActivityOutcome("Done")]
[ActivityStructure("elsascript.program", "1.0.0", SupportsScopedVariables = true)]
[ActivityChildSlot("Steps", "steps", "Steps", ActivityChildSlotCardinalities.Many)]
public sealed class ScriptProgram(IActivityRegistry registry, ActivityExposure exposure, ScriptRunReference? reference = null) : CompositeActivity
{
    [ActivityInput] public JsonElement Arguments { get; set; }
    public override string? IterationOf(JsonElement? state, ChildActivation child) => child.Tag;

    public override void Execute(CompositeContext context)
    {
        var plan = context.Structure<Plan>()!;
        var locals = JsonNode.Parse(Arguments.GetRawText())!.AsObject();
        Resume(context, plan, new Activation { Locals = locals }, reference?.Invoke(plan.Entry, Arguments));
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
            if (ScriptFrame.Handle(new Sink(context, plan, state, registry, exposure), state, new(failure.Code, failure.Message)))
                Resume(context, plan, state);
            return;
        }
        var value = child.Result is { } result ? JsonNode.Parse(result.GetRawText()) : null;
        var pin = plan.Pins[op.N];
        if (pin.Automatic)
        {
            var d = Resolve(registry, exposure, pin);
            value = ActivityCatalog.Project(ActivityCatalog.Describe(d), d, value, child.Outcome, child.Outcomes);
        }
        Record(context, state, plan, "completed", child.Outcome);
        state.Stack.Add(value);
        Resume(context, plan, state);
    }

    public override void OnChildFaulted(CompositeContext context, ChildFaulted child)
    {
        var state = context.GetState<Activation>()!;
        var plan = context.Structure<Plan>()!;
        Record(context, state, plan, "failed", child.Fault.Code + " · " + child.Fault.Message);
        context.PropagateChildFault(child);
    }

    private static ActivityDescriptor Resolve(IActivityRegistry registry, ActivityExposure policy, ActivityPin pin)
    {
        var registration = registry.Find(pin.Type, pin.Version);
        if (registration == null || registration.Unavailable != null || registration.Descriptor.Version != pin.Version ||
            ActivityCatalog.Digest(registration.Descriptor) != pin.Contract ||
            (pin.Automatic && !registration.Descriptor.Presentation.IsDiscoverable) ||
            (pin.Type is not ("ElsaScript.Delay" or "ElsaScript.Function") && !policy.Allows(registration.Descriptor)))
            throw new InvalidOperationException($"Missing, denied or incompatible activity {pin.Type} v{pin.Version}.");
        if (pin.Automatic) _ = ActivityCatalog.Describe(registration.Descriptor, allowWaiting: false);
        return registration.Descriptor;
    }

    private void Resume(CompositeContext context, Plan plan, Activation state, string? runReference = null) =>
        new ScriptFrame { Instructions = plan.Tape }.Run(new Sink(context, plan, state, registry, exposure, runReference), state);

    private static void Record(CompositeContext context, Activation state, Plan plan, string phase, string? detail = null, string? runReference = null)
    {
        var op = plan.Tape[state.Position - 1];
        var step = new ScriptEvent(phase, op.Name, op.At, state.Sequence, detail, runReference);
        context.Record(JsonSerializer.SerializeToElement(ScriptEvent.Prefix + JsonSerializer.Serialize(step)));
    }

    private sealed class Sink(CompositeContext context, Plan plan, Activation activation, IActivityRegistry registry, ActivityExposure exposure, string? runReference = null) : IFrameSink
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
            Resolve(registry, exposure, plan.Pins[op.N]);
            var args = scope[Compiler.Local]!.AsObject();
            var variables = new Dictionary<string, JsonElement>();
            foreach (var (i, argument) in plan.Arguments[op.N].Index())
            {
                var value = argument.Whole ? args : args["arg" + argument.Index];
                if (argument.Member != null) value = value![argument.Member];
                variables.Add("arg" + i, JsonSerializer.SerializeToElement(value));
            }
            context.SetState(state);
            Record(context, state, plan, "scheduled", runReference: runReference);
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
