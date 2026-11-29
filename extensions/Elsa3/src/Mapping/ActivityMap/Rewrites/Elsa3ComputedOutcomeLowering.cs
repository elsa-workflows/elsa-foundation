using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Acornima;
using Acornima.Ast;
using Elsa.Serialization.Core;
using Elsa3.Mapping.Conversion;
using Elsa3.Models;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.ActivityMap.Rewrites;

/// <summary>
/// Spec 1248: a Complete whose outcome is JavaScript. Elsa 4 needs literal outcomes, so the Complete becomes one Elsa 4
/// MatchFirst Switch. Its value evaluates the Elsa 3 script once and names the case for the result; each case holds a
/// literal Complete, converted as any literal Complete is (graph Complete in a reusable workflow, <c>finish</c> in a
/// plain one). A value that names no outcome of the workflow throws, so the Switch faults instead of silently stopping
/// as Elsa 3 did.
/// </summary>
internal static class Elsa3ComputedOutcomeLowering
{
    /// <summary>FR-002: list values are lowered while the outcome set has at most this many members (15 cases).</summary>
    internal const int ListCap = 4;

    private const string SwitchTypeKey = "Elsa.Activities.Switch.Activities.Switch";
    private const string CaseSlot = "Switch.Case";
    private const string ValueKey = "Value";
    private const string OutcomesMember = "Outcomes";

    /// <summary>The Complete's outcome, when it is a JavaScript expression with source text.</summary>
    public static bool TryGetScript(Elsa3RewriteContext context, out string property, out string script)
    {
        script = string.Empty;
        if (!context.TryGetProperty(OutcomesMember, out property, out var value) ||
            !Elsa3TypedValues.IsBound(value) ||
            !Elsa3TypedValues.TryGetExpression(value, out var type, out var expression) ||
            !string.Equals(type, "JavaScript", StringComparison.OrdinalIgnoreCase) ||
            expression.ValueKind != JsonValueKind.String)
            return false;

        script = expression.GetString() ?? string.Empty;
        return true;
    }

    public static async ValueTask ApplyAsync(Elsa3RewriteContext context, string property, string script, bool inRootFlowchart, CancellationToken cancellationToken)
    {
        // FR-010: placement is the literal Complete's.
        if (!context.IsReusable && !inRootFlowchart)
        {
            Elsa3TerminalPlacementRewrite.OutsideRootFlowchart(context, property);
            return;
        }

        var name = string.IsNullOrEmpty(context.Activity.Name) ? context.Activity.Id : context.Activity.Name;
        var lowering = Lower(script, name, context.Plan.Definition.Outcomes ?? [], context.IsReusable);
        if (lowering.ValueScript is null)
        {
            context.Error(UnsupportedMode,
                "The outcome is JavaScript that ends with a statement that is neither a return nor an expression, so its Elsa 3 result cannot be preserved as one Elsa 4 value.",
                "End the script with 'return' and the outcome, or with the outcome expression.",
                property);
            return;
        }

        var (outcomes, lowersLists, cases, labels, _) = lowering;
        var valueScript = lowering.ValueScript;
        if (labels.Distinct(StringComparer.Ordinal).Count() != labels.Count)
        {
            context.Error(UnsupportedMode,
                "A declared outcome is spelled like a list of other outcomes, so the converted cases cannot be told apart.",
                "Rename the outcome in the Elsa 3 workflow, or complete with literal outcomes.",
                property);
            return;
        }

        var resolution = await context.Resolver.ResolveCatalogTypeKeyAsync(SwitchTypeKey, cancellationToken);
        if (resolution.Failure is { } failure)
        {
            context.Error(failure.Code, failure.Message, failure.Guidance);
            return;
        }

        if (context.IsReusable && !lowersLists)
        {
            context.Warning(UnsupportedMode,
                $"The outcome is JavaScript, and the workflow has {outcomes.Count} outcomes with Done, more than the {ListCap} for which a list of outcomes converts; a script that returns several outcomes will fault.",
                "Declare fewer outcomes, or complete with literal outcomes where several are needed.",
                property);
        }

        context.RemoveProperty(OutcomesMember);
        context.Activity.AdditionalProperties.Remove(Elsa3.Mapping.Resolution.Elsa3IntrinsicContracts.OutcomeKey);
        context.Node.Resolved = resolution.Activity! with { Entry = context.Node.Resolved?.Entry };
        context.Node.Intrinsic = null;
        context.SetProperty(ValueKey, Elsa3TypedValues.CreateExpression("String", "JavaScript", valueScript));

        for (var index = 0; index < cases.Count; index++)
        {
            var child = context.AddChild(CaseSlot, labels[index], CaseComplete(context.Activity, index, cases[index]), $"{context.Node.JsonPath}.{property}");
            context.Node.Slots[^1] = context.Node.Slots[^1] with { ItemId = $"case-{index}" };
            if (child is not null)
                context.Plan.OutcomeCaseCompletes.Add(child);
        }
    }

    /// <summary>What a Complete named <paramref name="name"/> with the outcome <paramref name="script"/> lowers to.</summary>
    /// <param name="ValueScript">The Switch value, in Elsa 3 JavaScript; null when the script's value cannot be preserved.</param>
    internal sealed record Lowering(
        IReadOnlyList<string> Outcomes,
        bool LowersLists,
        IReadOnlyList<IReadOnlyList<string>> Cases,
        IReadOnlyList<string> Labels,
        string? ValueScript);

    internal static Lowering Lower(string script, string name, IEnumerable<string> declared, bool reusable)
    {
        var outcomes = OutcomeSet(declared);
        var lowersLists = reusable && outcomes.Count <= ListCap;
        var cases = Cases(outcomes, lowersLists);
        var labels = cases.Select(Label).ToArray();
        var listRefusal = lowersLists
            ? null
            : reusable
                ? $"a converted Complete with a computed outcome takes one outcome when the workflow has more than {ListCap} outcomes with Done"
                : "a workflow that is not reusable finishes with one outcome";
        var valueScript = TryReadValue(script, out var value)
            ? ValueScript(value, name, outcomes, cases, labels, listRefusal)
            : null;
        return new Lowering(outcomes, lowersLists, cases, labels, valueScript);
    }

    /// <summary>
    /// FR-003: the Elsa 3 script as one function call returning its result, a top-level <c>return</c> or the last
    /// expression's value. False when the script ends with any other statement, as the expression conversion refuses it.
    /// A script that does not parse is kept as it is, so the expression conversion reports it.
    /// </summary>
    internal static bool TryReadValue(string source, out string valueScript)
    {
        Script parsed;
        try
        {
            parsed = new Parser(new ParserOptions { AllowReturnOutsideFunction = true }).ParseScript(source);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            valueScript = Wrap(source);
            return true;
        }

        if (parsed.Body.Count == 0)
        {
            valueScript = Wrap(source);
            return true;
        }

        switch (parsed.Body[^1])
        {
            case ReturnStatement:
                valueScript = Wrap(source);
                return true;
            case ExpressionStatement last:
                valueScript = Wrap(source.Insert(last.Start, "return "));
                return true;
            default:
                valueScript = string.Empty;
                return false;
        }

        // One line each for the source and the close, so a trailing line comment cannot swallow the call.
        static string Wrap(string body) => $"(function () {{\n{body}\n}})()";
    }

    /// <summary>FR-002: the declared outcomes and Done, distinct, compared exactly, in ordinal order.</summary>
    internal static IReadOnlyList<string> OutcomeSet(IEnumerable<string> declared) =>
        declared
            .Where(outcome => !string.IsNullOrEmpty(outcome))
            .Append(Elsa3TerminalPlacementRewrite.Done)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>One case per single outcome, then, when lists are lowered, one per larger subset, smallest first.</summary>
    internal static IReadOnlyList<IReadOnlyList<string>> Cases(IReadOnlyList<string> outcomes, bool lowersLists)
    {
        var cases = new List<IReadOnlyList<string>>();
        var maxSize = lowersLists ? outcomes.Count : 1;
        for (var size = 1; size <= maxSize; size++)
            Subsets(outcomes, size, 0, [], cases);
        return cases;

        static void Subsets(IReadOnlyList<string> items, int size, int start, List<string> current, List<IReadOnlyList<string>> into)
        {
            if (current.Count == size)
            {
                into.Add(current.ToArray());
                return;
            }

            for (var index = start; index < items.Count; index++)
            {
                current.Add(items[index]);
                Subsets(items, size, index + 1, current, into);
                current.RemoveAt(current.Count - 1);
            }
        }
    }

    /// <summary>A single outcome's case is labelled by the outcome; a list's by its JSON text.</summary>
    internal static string Label(IReadOnlyList<string> outcomes) =>
        outcomes.Count == 1 ? outcomes[0] : JsonSerializer.Serialize(outcomes, JsonBaseline.Options);

    /// <summary>
    /// FR-004 and FR-005, in one script evaluated once: the Elsa 3 value, read as an outcome name or a list of names, is
    /// looked up among the cases; anything else throws with the value and the outcomes the Complete may name. Nothing is
    /// sorted or changed in place, so a value read from a variable or input is only read.
    /// </summary>
    private static string ValueScript(
        string valueScript,
        string name,
        IReadOnlyList<string> outcomes,
        IReadOnlyList<IReadOnlyList<string>> cases,
        IReadOnlyList<string> labels,
        string? listRefusal) =>
        new StringBuilder()
            .Append("(function (outcomeValue, completeName, declaredOutcomes, outcomeCases, caseLabels, listRefusal) {\n")
            .Append("  function describeOutcome(item) {\n")
            .Append("    if (typeof item === 'string') { return \"'\" + item + \"'\"; }\n")
            .Append("    try { var text = JSON.stringify(item); return text === undefined ? String(item) : text; } catch (error) { return String(item); }\n")
            .Append("  }\n")
            .Append("  function refuseOutcome(reason) {\n")
            .Append("    throw new Error(\"Complete '\" + completeName + \"' got \" + describeOutcome(outcomeValue) + \", \" + reason + \". It may complete with \" + declaredOutcomes.map(describeOutcome).join(\", \") + \", or a list of them.\");\n")
            .Append("  }\n")
            .Append("  var names = outcomeValue === null || outcomeValue === undefined ? ['Done']\n")
            .Append("    : typeof outcomeValue === 'string' ? [outcomeValue]\n")
            .Append("    : Array.isArray(outcomeValue) ? outcomeValue\n")
            .Append("    : refuseOutcome('which is neither an outcome name nor a list of outcome names');\n")
            .Append("  if (names.length === 0) { refuseOutcome('which names no outcome'); }\n")
            .Append("  if (names.some(function (item) { return typeof item !== 'string'; })) { refuseOutcome('whose items are not all outcome names'); }\n")
            .Append("  var named = names.filter(function (item, index) { return names.indexOf(item) === index; });\n")
            .Append("  var undeclared = named.filter(function (item) { return declaredOutcomes.indexOf(item) < 0; });\n")
            .Append("  if (undeclared.length > 0) { refuseOutcome('which names ' + undeclared.map(describeOutcome).join(', ') + ', not an outcome of this workflow'); }\n")
            .Append("  if (named.length > 1 && listRefusal !== null) { refuseOutcome('which names several outcomes; ' + listRefusal); }\n")
            .Append("  for (var index = 0; index < outcomeCases.length; index++) {\n")
            .Append("    var candidate = outcomeCases[index];\n")
            .Append("    if (candidate.length === named.length && candidate.every(function (item) { return named.indexOf(item) >= 0; })) { return caseLabels[index]; }\n")
            .Append("  }\n")
            .Append("  refuseOutcome('which no converted case completes with');\n")
            .Append("})(\n")
            .Append(valueScript)
            .Append(",\n  ").Append(Json(name))
            .Append(", ").Append(Json(outcomes))
            .Append(", ").Append(Json(cases))
            .Append(", ").Append(Json(labels))
            .Append(", ").Append(listRefusal is null ? "null" : Json(listRefusal))
            .Append(")")
            .ToString();

    /// <summary>The Elsa 3 literal Complete of one case, converted like any other.</summary>
    private static JsonElement CaseComplete(Elsa3Activity complete, int index, IReadOnlyList<string> outcomes)
    {
        var id = $"{complete.Id}-outcome-{index + 1}";
        return JsonSerializer.SerializeToElement(new JsonObject
        {
            ["id"] = id,
            ["nodeId"] = string.IsNullOrEmpty(complete.NodeId) ? id : $"{complete.NodeId}-outcome-{index + 1}",
            ["name"] = $"{complete.Name ?? complete.Id} ({Label(outcomes)})",
            ["type"] = complete.Type,
            ["version"] = complete.Version ?? 1,
            ["outcomes"] = new JsonObject
            {
                ["typeName"] = "Object",
                ["expression"] = new JsonObject
                {
                    ["type"] = "Literal",
                    ["value"] = JsonSerializer.Serialize(outcomes, JsonBaseline.Options)
                }
            }
        }, JsonBaseline.Options);
    }

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonBaseline.Options);
}
