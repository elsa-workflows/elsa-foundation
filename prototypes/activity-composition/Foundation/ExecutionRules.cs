using System.Text.Json;
using Elsa.Workflows.Design.Core.Models;

namespace Innovation.ActivityComposition.Foundation;

/// <summary>Prototype adapters for built-in contracts. A slot projection alone is not proof of execution.</summary>
public static class ExecutionRules
{
    public static IReadOnlyList<Occurrence>? Children(Occurrence parent) =>
        (parent.Contract?.Version, parent.TypeKey, parent.Node.Structure?.Kind) switch
        {
            ("1.0.0", "Elsa.Sequence", "elsa.sequence.structure") => parent.Children,
            ("1.0.0", "Elsa.If", "elsa.if.structure") => Branches(parent),
            (_, "Elsa.Sequence" or "Elsa.If", _) => null,
            (_, _, null) => [],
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
