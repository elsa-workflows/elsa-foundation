using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;

namespace Innovation.ActivityComposition.Foundation;

/// <summary>Prototype adapters for built-in contracts. A slot projection alone is not proof of execution.</summary>
public static class ExecutionRules
{
    public static IReadOnlyList<Occurrence>? Children(Occurrence parent) =>
        (parent.TypeKey, parent.Node.Structure?.Kind) switch
        {
            ("Elsa.Sequence", "elsa.sequence.structure") => parent.Children,
            ("Elsa.If", "elsa.if.structure") => Branches(parent),
            ("Elsa.Sequence" or "Elsa.If", _) => null,
            (_, null) => [],
            _ => null
        };

    private static IReadOnlyList<Occurrence> Branches(Occurrence parent)
    {
        if (ReadBoolean(parent.Node, "Condition") is not { } condition) return parent.Children;
        var slot = condition ? "If.Then" : "If.Else";
        return parent.Children.Where(child => child.Slot == slot).ToArray();
    }

    // Both If.Condition and DispatchWorkflow.WaitForCompletion default to false.
    // Never evaluate user expressions or inspect their text as if it were a literal.
    internal static bool? ReadBoolean(ActivityNode node, string key)
    {
        var bindings = node.Inputs.Where(input => input.ReferenceKey == key).Take(2).ToArray();
        if (bindings.Length == 0) return false;
        if (bindings.Length != 1) return null;
        var input = bindings[0];
        if (input.Conversion is not null || input.EvaluatorType is not null ||
            !(string.IsNullOrEmpty(input.Value.ExpressionType) ||
              string.Equals(input.Value.ExpressionType, "Literal", StringComparison.OrdinalIgnoreCase)))
            return null;
        return input.Value.Value?.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }
}

/// <summary>Can this invocation establish a durable wait in the caller's run?</summary>
public sealed class MaySuspend : AnyCharacteristic
{
    public const string Id = "elsa.may-suspend";
    public override string Key => Id;

    public override Fact Inspect(Occurrence occurrence)
    {
        if (occurrence.Node.ExecutionPlacement != ActivityExecutionPlacement.Inline)
            return new(Answer.Unknown, "Background placement has no adapter in this prototype.");

        return occurrence.TypeKey switch
        {
            "Elsa.Sequence" or "Elsa.If" => new(Answer.No, "The container only schedules child work."),
            "Elsa.WriteLine" => new(Answer.No, "Writes a line and completes inline."),
            "Elsa.Delay" => new(Answer.Yes, "Delay establishes a durable timer."),
            "Elsa.DispatchWorkflow" => ExecutionRules.ReadBoolean(occurrence.Node, "WaitForCompletion") switch
            {
                false => new(Answer.No, "Dispatch returns without waiting for the child run."),
                true => new(Answer.Yes, "WaitForCompletion is true. Dispatch waits for the child run."),
                null => new(Answer.Yes, "WaitForCompletion could be true at runtime.")
            },
            _ => new(Answer.Unknown, "Missing suspension contract.")
        };
    }
}
