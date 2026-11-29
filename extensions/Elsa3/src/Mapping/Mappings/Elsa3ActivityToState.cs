using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Conversion;
using Elsa3.Models;
using ArgumentState = Elsa.Workflows.Design.Core.Models.ArgumentState;
using ArgumentValue = Elsa.Expressions.Core.Models.ArgumentValue;

namespace Elsa3.Mapping.Mappings;

/// <summary>
/// Maps a normalized and lowered Elsa 3 activity tree to Elsa 4 <see cref="ActivityNode"/>s: each node references the
/// activity version its plan resolved, keeps the bindings stored under declared input and output keys, carries its
/// intrinsic contract, and gets the native structure of its target (research R-6). Reached through
/// <see cref="IElsa3DefinitionConverter"/>, which runs normalization and lowering first.
/// </summary>
public sealed class Elsa3ActivityToState
{
    /// <summary>The mapped root, or null when the plan holds no root node.</summary>
    internal ActivityNode? Map(Elsa3ConversionPlan plan, Elsa3Activity root)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(root);
        var mapped = new Dictionary<Elsa3Activity, ActivityNode>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(Elsa3Activity Activity, bool ChildrenVisited)>();
        stack.Push((root, false));
        while (stack.TryPop(out var frame))
        {
            if (!frame.ChildrenVisited)
            {
                stack.Push((frame.Activity, true));
                var children = frame.Activity.Activities ?? [];
                for (var index = children.Count - 1; index >= 0; index--)
                    stack.Push((children[index], false));
                continue;
            }

            if (plan.Find(frame.Activity) is not { Resolved: { } resolved } nodePlan)
                continue;

            var inputs = new List<ArgumentState>();
            var outputs = new List<ArgumentState>();
            foreach (var (key, value) in frame.Activity.AdditionalProperties)
            {
                var isInput = resolved.Inputs.Any(input => StringComparer.Ordinal.Equals(input.ReferenceKey, key));
                var isOutput = !isInput && resolved.Outputs.Any(output => StringComparer.Ordinal.Equals(output.ReferenceKey, key));
                if (!isInput && !isOutput)
                    continue;

                // A value that carries no expression (an output's bare memory reference, already lowered away, or a
                // JSON null the member pass did not convert) is dropped: an untyped binding cannot be published.
                if (!TryGetArgument(key, value, out var argument))
                    continue;
                if (isInput && resolved.Inputs.First(input => StringComparer.Ordinal.Equals(input.ReferenceKey, key)).Type.CollectionKind
                        is Elsa.Primitives.Models.CollectionKind.Array or Elsa.Primitives.Models.CollectionKind.List)
                    argument = WithJsonListLiteral(argument);
                (isInput ? inputs : outputs).Add(argument);
            }

            var node = new ActivityNode(
                Elsa3ConversionDiagnostics.NodeId(frame.Activity),
                resolved.ActivityVersionId,
                inputs,
                outputs,
                Elsa3NativeStructureBuilder.Build(nodePlan, mapped))
            {
                Intrinsic = nodePlan.Intrinsic
            };
            mapped.Add(frame.Activity, node);
        }

        return mapped.GetValueOrDefault(root);
        // NOTE: Elsa-3 per-activity designer position/size in source.Metadata.Designer is not carried into
        // ActivityNode; display metadata lives on the WorkflowDefinitionVersionLayout sibling, and no issue tracks
        // populating it from the import.
    }

    /// <summary>
    /// A literal bound to a collection input whose text is a JSON array (Elsa 3 converted such text to the list, for
    /// example <c>["Approved","Rejected"]</c> or <c>[200,404]</c>) becomes that JSON array. Elsa 4 reads literal text
    /// for a collection as a comma-separated list, so the brackets and quotes would otherwise become part of the items.
    /// </summary>
    private static ArgumentState WithJsonListLiteral(ArgumentState argument)
    {
        if (!string.Equals(argument.Value.ExpressionType, Elsa3TypedValues.Literal, StringComparison.OrdinalIgnoreCase) ||
            argument.Value.Value is not JsonElement { ValueKind: JsonValueKind.String } literal ||
            literal.GetString() is not { } text ||
            !text.TrimStart().StartsWith('['))
            return argument;
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Array
                ? argument with { Value = ArgumentValue.FromClr(document.RootElement.Clone(), argument.Value.ExpressionType) }
                : argument;
        }
        catch (JsonException)
        {
            return argument;
        }
    }

    internal static bool TryGetArgument(string key, JsonElement jsonElement, out ArgumentState argument)
    {
        argument = ArgumentState.Null(key);
        // A typed null: the conversion of a null member whose Elsa 4 input accepts null (spec 267).
        if (Elsa3TypedValues.IsNullLiteral(jsonElement))
        {
            argument = new ArgumentState(key, ArgumentValue.FromClr(null, Elsa3TypedValues.Literal), null, null, null, null);
            return true;
        }

        if (!Elsa3TypedValues.TryGetExpression(jsonElement, out var expressionType, out var expressionValue))
            return false;

        object value = expressionValue.ValueKind == JsonValueKind.String
            ? expressionValue.GetString()!
            : expressionValue.Clone();
        // Spec 1250: a conversion the converter chose (a ParsedContent capture parses ResponseBody as JSON).
        var conversion = Elsa3TypedValues.TryGetMarker(jsonElement, Elsa3TypedValues.ConversionMarker, out var mode) &&
                         Enum.TryParse<AuthoredValueConversionMode>(mode, ignoreCase: false, out var parsed)
            ? new AuthoredValueConversionRequest(parsed)
            : null;
        argument = new ArgumentState(key, ArgumentValue.FromClr(value, expressionType), null, null, null, null, conversion);
        return true;
    }
}

/// <summary>
/// The exact reusable activity version a reference node is rewritten to, with the inputs that version declares (their
/// reference keys are what the node's bindings are stored under), its output names and the outcome names it completes
/// with, which a caller's flowchart connections route by (null: only <c>Done</c>).
/// </summary>
public sealed record Elsa3ActivityExactReplacement(
    string ActivityVersionId,
    IReadOnlyCollection<InputDefinition> Inputs,
    IReadOnlySet<string> OutputNames,
    IReadOnlySet<string>? OutcomeNames = null);
