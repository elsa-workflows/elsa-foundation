using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using ElsaScript.Native;
using ScriptFault = Kernel.Native.ActivityFault;

namespace ElsaScript.Hosting;

internal sealed record Invocation(JsonObject Locals, string[] Path, string? Parent = null, JsonArray? Items = null);
internal sealed record JoinPlan(JoinSpec Spec, string[] IterationValues);
internal sealed record JoinState(Invocation Invocation, Batch Batch);

// Language faults cross local scopes as data. Actual Elsa incidents retain the host's incident strategy.
internal sealed record ScopeResult(JsonNode? Value, JsonObject? Error)
{
    internal static void Complete(CompositeContext context, JsonNode? value, ScriptFault? fault = null) =>
        context.Complete(result: JsonSerializer.SerializeToElement(new ScopeResult(value, fault == null ? null : Faults.AsRecord(fault))));

    internal static ScopeResult Read(ChildCompleted child) => child.Result?.Deserialize<ScopeResult>()
        ?? throw new InvalidDataException("A script scope did not return a result.");
}

[Activity("ElsaScript.Join"), Elsa.Activities.Version("1.0.0"), ActivityOutcome("Done")]
[ActivityStructure("elsascript.join", "1.0.0", SupportsScopedVariables = true)]
[ActivityChildSlot("Branches", "branches", "Branches", ActivityChildSlotCardinalities.Many)]
public sealed class ScriptJoin : CompositeActivity
{
    [ActivityInput, Required] public JsonElement Arguments { get; set; }
    public override string? IterationOf(JsonElement? state, ChildActivation child) => child.Tag;

    public override void Execute(CompositeContext context)
    {
        var call = Arguments.Deserialize<Invocation>()!;
        var spec = context.Structure<JoinPlan>()!.Spec;
        var count = call.Items?.Count ?? spec.Keys.Length;
        Advance(context, spec, new(call, new Batch { Results = new JsonNode?[count] }));
    }

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        var current = context.GetState<JoinState>()!;
        var result = ScopeResult.Read(child);
        current.Batch.Settle(int.Parse(child.Tag!, CultureInfo.InvariantCulture), result.Value,
            result.Error == null ? null : Faults.FromRecord(result.Error));
        Advance(context, context.Structure<JoinPlan>()!.Spec, current);
    }

    public override void OnChildFaulted(CompositeContext context, ChildFaulted child) => context.PropagateChildFault(child);

    private static void Advance(CompositeContext context, JoinSpec spec, JoinState state)
    {
        var (call, batch) = state;
        var children = context.Children("Branches");
        batch.Fill(spec, call.Locals, call.Items, (index, locals) =>
        {
            var tag = index.ToString(CultureInfo.InvariantCulture);
            var label = spec.Item == null ? spec.Keys[index] : $"{spec.Item}[{tag}]";
            var argument = new Invocation(locals, [.. call.Path, label], call.Parent);
            context.Schedule(children[spec.Item == null ? index : 0], tag,
                new Dictionary<string, JsonElement> { ["arg0"] = JsonSerializer.SerializeToElement(argument) });
        });
        if (batch.Active > 0) context.SetState(state);
        else if (batch.Faults.Count > 0) ScopeResult.Complete(context, null, Faults.Combine(batch.Faults, spec.Keys));
        else ScopeResult.Complete(context, batch.Collect(spec));
    }
}
