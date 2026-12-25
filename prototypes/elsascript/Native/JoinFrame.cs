using System.Text.Json;
using System.Text.Json.Nodes;
using Kernel.Native;

namespace ElsaScript.Native;

public static class Faults
{
    private const string Aggregate = "ElsaScript.ParallelFault";
    public static JsonObject AsRecord(ActivityFault fault) => fault.Category == Aggregate
        ? JsonNode.Parse(fault.Message)!.AsObject()
        : new() { ["code"] = fault.Code, ["message"] = fault.Message, ["causes"] = new JsonArray() };
    internal static ActivityFault FromRecord(JsonObject data) => data["code"]!.GetValue<string>() == "ParallelFault"
        ? new ActivityFault("ParallelFault", data.ToJsonString()) { Category = Aggregate }
        : new(data["code"]!.GetValue<string>(), data["message"]!.GetValue<string>());

    internal static ActivityFault Combine(SortedDictionary<int, ActivityFault> faults, string[] keys)
    {
        var causes = new JsonArray();
        foreach (var (index, error) in faults)
        {
            var prefix = keys.Length == 0 ? $"[{index}]" : keys[index];
            var fault = AsRecord(error);
            var nested = fault["causes"]!.AsArray();
            if (nested.Count == 0)
            {
                causes.Add(new JsonObject { ["path"] = prefix, ["code"] = error.Code, ["message"] = error.Message });
                continue;
            }
            foreach (var leaf in nested)
            {
                var cause = leaf!.DeepClone();
                var path = cause["path"]!.GetValue<string>();
                cause["path"] = prefix + (path.StartsWith('[') ? "" : ".") + path;
                causes.Add(cause);
            }
        }
        return FromRecord(new JsonObject
        {
            ["code"] = "ParallelFault",
            ["message"] = $"{causes.Count} parallel operation(s) failed.",
            ["causes"] = causes
        });
    }
}

internal sealed class Batch
{
    public int Next { get; set; }
    public int Active { get; set; }
    public JsonNode?[] Results { get; set; } = [];
    public SortedDictionary<int, ActivityFault> Faults { get; set; } = [];

    public void Settle(int index, JsonNode? result, ActivityFault? fault)
    {
        if (fault != null) Faults.Add(index, fault);
        else Results[index] = result?.DeepClone();
        Active--;
    }

    public void Fill(JoinSpec spec, JsonObject environment, JsonArray? items, Action<int, JsonObject> schedule)
    {
        while (Next < Results.Length && Active < spec.Limit)
        {
            var index = Next++;
            var locals = environment.DeepClone().AsObject();
            if (spec.Item != null) locals[spec.Item] = items![index]?.DeepClone();
            schedule(index, locals);
            Active++;
        }
    }

    public JsonNode Collect(JoinSpec spec)
    {
        if (spec.Item != null) return new JsonArray(Results);
        var record = new JsonObject();
        for (int i = 0; i < spec.Keys.Length; i++) record.Add(spec.Keys[i], Results[i]);
        return record;
    }
}

internal sealed class JoinFrame : CompositeActivity
{
    [Input] public JoinSpec Spec { get; set; } = null!;
    [Input] public JsonObject Environment { get; set; } = [];
    [Input] public JsonArray? Items { get; set; }

    protected override string? IterationOf(JsonNode? state, string? childTag,
        IReadOnlyDictionary<string, JsonNode?>? childScope, string? childLexicalScope) => childTag;

    protected override void Execute(CompositeContext context) => Advance(context, new Batch
    {
        Results = new JsonNode?[Items?.Count ?? Spec.Keys.Length]
    });

    protected override void OnChildCompleted(CompositeContext context, ChildCompleted child) =>
        Settle(context, child.Tag!, child.Result, null);

    protected override void OnChildFaulted(CompositeContext context, ChildFaulted child) =>
        Settle(context, child.Tag!, null, child.Fault);

    private void Settle(CompositeContext context, string tag, JsonNode? result, ActivityFault? fault)
    {
        var batch = context.GetState<Batch>();
        var index = int.Parse(tag, System.Globalization.CultureInfo.InvariantCulture);
        batch.Settle(index, result, fault);
        Advance(context, batch);
    }

    private void Advance(CompositeContext context, Batch batch)
    {
        batch.Fill(Spec, Environment, Items, (index, locals) =>
            context.Schedule(context.Children[Spec.Item == null ? index : 0],
                index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                new Dictionary<string, JsonNode?> { [Compiler.Local] = locals }));
        if (batch.Active > 0) context.SetState(batch);
        else if (batch.Faults.Count > 0) context.Fault(Faults.Combine(batch.Faults, Spec.Keys));
        else context.Complete(result: batch.Collect(Spec));
    }
}
