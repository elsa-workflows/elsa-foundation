using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using ElsaScript.Native;
using ElsaScript.Activities;

namespace ElsaScript.Hosting;

/// <summary>Optional application projection of a safe, non-secret reference to include in the run journal.</summary>
public delegate string? ScriptRunReference(string entry, JsonElement arguments);

/// <summary>Optional redacted label for one activity occurrence. No arguments are journaled by default.</summary>
public delegate string? ScriptStepLabel(string name, JsonObject arguments);

public sealed record ScriptEvent(string Phase, string Name, Location At, int Sequence, string? Detail, string? Reference = null,
    string? Frame = null, string[]? Path = null, string? Parent = null, string? Label = null, string[]? Causes = null, string? ChildRun = null, string? Target = null, string? Version = null)
{
    internal const string Prefix = "elsascript.step:";
    public static ScriptEvent? Read(string line)
    {
        if (!line.StartsWith("\"activity:", StringComparison.Ordinal) || !line.Contains(Prefix, StringComparison.Ordinal)) return null;
        var marker = JsonSerializer.Deserialize<string>(line)!.Split(':', 5);
        return marker.Length == 5 && marker[3] == "elsascript.step"
            ? JsonSerializer.Deserialize<ScriptEvent>(marker[4]) : null;
    }
}

internal sealed record FrameState(Activation Activation, string[] Path, string? Parent);
internal sealed record Plan(string? Source, string Entry, Instruction[] Tape,
    Argument[][] Arguments, FailureOutcome?[] Failures, ActivityPin?[] Pins, string[] IterationValues, string[] Imports);

[Activity("ElsaScript.Program"), Elsa.Activities.Version("1.0.0"), ActivityOutcome("Done")]
[ActivityStructure("elsascript.program", "1.0.0", SupportsScopedVariables = true)]
[ActivityChildSlot("Steps", "steps", "Steps", ActivityChildSlotCardinalities.Many)]
public sealed class ScriptProgram(IActivityRegistry registry, ActivityExposure exposure, ScriptRunReference? reference = null, ScriptStepLabel? label = null, WorkflowExposure? policy = null) : CompositeActivity
{
    [ActivityInput] public JsonElement Arguments { get; set; }
    public override string? IterationOf(JsonElement? state, ChildActivation child) => child.Tag;

    public override void Execute(CompositeContext context)
    {
        var plan = context.Structure<Plan>()!;
        var root = plan.Source != null;
        var call = root ? new Invocation(JsonNode.Parse(Arguments.GetRawText())!.AsObject(), []) : Arguments.Deserialize<Invocation>()!;
        Resume(context, plan, new(new Activation { Locals = call.Locals }, call.Path, call.Parent), root ? reference?.Invoke(plan.Entry, Arguments) : null);
    }

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        if (child.Child == "result")
        {
            context.Complete();
            return;
        }
        var frame = context.GetState<FrameState>()!;
        var state = frame.Activation;
        var plan = context.Structure<Plan>()!;
        var op = plan.Tape[state.Position - 1];
        var pin = plan.Pins[op.N];
        string? childRun = null;
        JsonNode? value;
        if (pin == null)
        {
            var result = ScopeResult.Read(child);
            if (result.Error != null) { Fail(Faults.FromRecord(result.Error)); return; }
            value = result.Value;
        }
        else if (pin.Workflow is { } contract)
        {
            var receipt = child.Result?.Deserialize<RunEnded>(JsonSerializerOptions.Web)
                ?? throw new InvalidDataException("Missing child receipt.");
            childRun = receipt.RunId;
            if (receipt.Status != "Finished")
            {
                Fail(new("Child" + receipt.Status, $"{contract.Id} ended with status {receipt.Status}."));
                return;
            }
            if (receipt.Output is not { ValueKind: JsonValueKind.Object } output || !output.TryGetProperty("result", out var returned)
                || !contract.Signature.Result.Matches(value = JsonNode.Parse(returned.GetRawText())))
            {
                Fail(new("InvalidChildResult", $"Expected {contract.Signature.Result} from {contract.Id}."));
                return;
            }
        }
        else
        {
            if (plan.Failures[op.N] is { } failure && child.Outcome == failure.Outcome)
            {
                Fail(new(failure.Code, failure.Message));
                return;
            }
            value = child.Result is { } raw ? JsonNode.Parse(raw.GetRawText()) : null;
            if (pin.Automatic)
            {
                var d = Resolve(registry, exposure, pin);
                value = ActivityCatalog.Project(ActivityCatalog.Describe(d), d, value, child.Outcome, child.Outcomes);
            }
        }
        Record(context, frame, plan, "completed", child.Outcome, childRun: childRun);
        state.Stack.Add(value);
        Resume(context, plan, frame);

        void Fail(Kernel.Native.ActivityFault fault)
        {
            var error = Faults.AsRecord(fault);
            var causes = error["causes"]!.AsArray().Select(cause => cause!["path"]!.GetValue<string>()).ToArray();
            Record(context, frame, plan, "failed", fault.Code + " · " + error["message"], causes: causes, childRun: childRun);
            if (ScriptFrame.Handle(new Sink(context, plan, frame, registry, exposure, label, policy), state, fault))
                Resume(context, plan, frame);
        }
    }

    public override void OnChildFaulted(CompositeContext context, ChildFaulted child)
    {
        var frame = context.GetState<FrameState>()!;
        Record(context, frame, context.Structure<Plan>()!, "failed", child.Fault.Code + " · " + child.Fault.Message);
        context.PropagateChildFault(child);
    }

    internal static ActivityDescriptor Resolve(IActivityRegistry registry, ActivityExposure policy, ActivityPin pin)
    {
        var registration = registry.Find(pin.Type, pin.Version);
        if (registration == null || registration.Unavailable != null || registration.Descriptor.Version != pin.Version ||
            ActivityCatalog.Digest(registration.Descriptor) != pin.Contract ||
            (pin.Automatic && !registration.Descriptor.Presentation.IsDiscoverable) ||
            (pin.Type is not ("ElsaScript.Delay" or "ElsaScript.Function" or "ElsaScript.Call") && !policy.Allows(registration.Descriptor)))
            throw new InvalidOperationException($"Missing, denied or incompatible activity {pin.Type} v{pin.Version}.");
        if (pin.Automatic) _ = ActivityCatalog.Describe(registration.Descriptor, allowWaiting: false);
        return registration.Descriptor;
    }

    private void Resume(CompositeContext context, Plan plan, FrameState state, string? runReference = null) =>
        new ScriptFrame { Instructions = plan.Tape }.Run(new Sink(context, plan, state, registry, exposure, label, policy, runReference), state.Activation);

    private static void Record(CompositeContext context, FrameState frame, Plan plan, string phase, string? detail = null, string? runReference = null, string? caption = null, string[]? causes = null, string? childRun = null)
    {
        var state = frame.Activation;
        var op = plan.Tape[state.Position - 1];
        var name = op.Code == Op.Fork ? op.Name.Length == 0 ? "parallel" : "parallel for" : op.Name;
        var target = op.Code == Op.Call ? plan.Pins[op.N]?.Workflow : null;
        var step = new ScriptEvent(phase, name, op.At, state.Sequence, detail, runReference, context.ActivationId, frame.Path, frame.Parent, caption, causes, childRun, target?.Id, target?.Version);
        context.Record(JsonSerializer.SerializeToElement(ScriptEvent.Prefix + JsonSerializer.Serialize(step)));
    }

    private sealed class Sink(CompositeContext context, Plan plan, FrameState activation, IActivityRegistry registry, ActivityExposure exposure, ScriptStepLabel? caption, WorkflowExposure? exposurePolicy, string? runReference = null) : IFrameSink
    {
        public void Complete(JsonNode? result)
        {
            Record(context, activation, plan, "returned");
            if (plan.Source == null) { ScopeResult.Complete(context, result); return; }
            context.SetState(activation);
            context.Schedule("result", "output", new Dictionary<string, JsonElement> { ["arg0"] = JsonSerializer.SerializeToElement(result) });
        }

        public void Fault(Kernel.Native.ActivityFault fault)
        {
            Record(context, activation, plan, "faulted", fault.Code + " · " + Faults.AsRecord(fault)["message"]);
            if (plan.Source == null) ScopeResult.Complete(context, null, fault);
            else context.Fault(new(fault.Code, fault.Message));
        }

        public void Schedule(Activation state, Instruction op, string tag, Dictionary<string, JsonNode?> scope)
        {
            var pin = plan.Pins[op.N];
            var args = scope[Compiler.Local]!.AsObject();
            var variables = new Dictionary<string, JsonElement>();
            if (pin == null)
            {
                var path = op.Code == Op.Call ? [.. activation.Path, op.Name] : activation.Path;
                var invocation = new Invocation(args, path, context.ActivationId + "/" + tag, scope.GetValueOrDefault("__items")?.AsArray());
                variables.Add("arg0", JsonSerializer.SerializeToElement(invocation));
            }
            else
            {
                Resolve(registry, exposure, pin);
                if (pin.Workflow is { } contract)
                {
                    if (exposurePolicy == null || !exposurePolicy.Allows(contract.Id))
                        throw new InvalidOperationException("This host does not expose the selected child workflow.");
                    args = new JsonObject(contract.Parameters.Select((name, i) =>
                        KeyValuePair.Create(name, args["arg" + i]?.DeepClone())));
                }
            }
            foreach (var (i, argument) in plan.Arguments[op.N].Index())
            {
                var value = argument.Whole ? args : args["arg" + argument.Index];
                if (argument.Member != null) value = value![argument.Member];
                variables.Add("arg" + i, JsonSerializer.SerializeToElement(value));
            }
            context.SetState(activation);
            Record(context, activation, plan, "scheduled", runReference: runReference,
                caption: pin == null ? null : caption?.Invoke(op.Name, args));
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
