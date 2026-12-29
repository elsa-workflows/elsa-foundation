using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Acornima;
using Acornima.Ast;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;
using Elsa3.Mapping.Conversion;

namespace Elsa3.Mapping.ActivityMap.Rewrites;

/// <summary>
/// Switch and FlowSwitch (R7). In MatchFirst mode Elsa 3 evaluates each case's condition and takes the first true one;
/// Elsa 4 compares one <c>Value</c> to each case's <c>match</c>. The rewrite synthesizes <c>Value</c> as a JavaScript
/// expression returning the label of the first true case, keys each case by its label, and routes case and default
/// activities into the <c>Switch.Case[{match}]</c> and <c>Switch.Default</c> slots. In MatchAny mode Elsa 3 takes every
/// true case; the Elsa 4 Switch in <c>MatchAny</c> mode does the same from one Boolean condition per case (spec 1208
/// FR-028), so each case keeps its own condition and recursively converted body (S-12). A JavaScript mode with cases
/// keeps the one Switch in MatchAny mode, each case condition reading the mode (spec 1246); with no cases the mode decides
/// nothing and is dropped. Other expression modes remain refused. The normalized/lowered new body-containing shape receives scoped control-outcome safety checks.
/// </summary>
internal sealed class Elsa3SwitchValueSynthesisRewrite : IElsa3NodeRewrite
{
    private const string ValueKey = "Value";
    private const string CaseSlot = "Switch.Case";
    private const string ModeField = "mode";
    private const string MatchAnyMode = "MatchAny";

    public Elsa3NodeRewriteKind Kind => Elsa3NodeRewriteKind.SwitchValueSynthesis;

    /// <summary>The node property that holds a MatchAny case's condition until the native structure takes it.</summary>
    internal static string ConditionProperty(string caseId) => $"Case:{caseId}:Condition";

    public ValueTask ApplyAsync(Elsa3RewriteContext context, CancellationToken cancellationToken)
    {
        var matchAny = false;
        // Spec 1246: a JavaScript mode, as the body of a function returning Elsa 3's mode value.
        string? modeScript = null;
        if (context.TryGetProperty("Mode", out var modeProperty, out var mode) && Elsa3TypedValues.IsBound(mode))
        {
            var isLiteral = Elsa3TypedValues.TryGetLiteral(mode, out var text);
            var literal = isLiteral ? text?.Trim() : null;
            matchAny = literal is not null && (literal.Equals(MatchAnyMode, StringComparison.OrdinalIgnoreCase) || literal == "1");
            var matchFirst = literal is not null && (literal.Equals("MatchFirst", StringComparison.OrdinalIgnoreCase) || literal == "0");
            if (!isLiteral)
            {
                if (!TryModeScript(mode, out modeScript, out var modeReason))
                {
                    context.Error(UnsupportedMode,
                        $"The switch mode is set by an expression that {modeReason}, so its value cannot be read when the switch runs.",
                        "Set the mode to MatchFirst or MatchAny literally, or write it as a JavaScript expression that ends with its value.",
                        modeProperty);
                    return ValueTask.CompletedTask;
                }
            }
            else if (!matchAny && !matchFirst)
            {
                context.Error(UnsupportedMode,
                    "The switch mode is neither MatchFirst nor MatchAny, so it has no Elsa 4 counterpart; Elsa 4 takes the first matching case (MatchFirst) or every matching case (MatchAny).",
                    "Set the mode to MatchFirst or MatchAny literally, or split the switch into separate decisions.",
                    modeProperty);
                return ValueTask.CompletedTask;
            }
        }

        var hasCases = context.TryGetProperty("Cases", out var casesProperty, out var cases) && cases.ValueKind == JsonValueKind.Array;
        if (modeScript is not null)
        {
            if (!hasCases || cases.GetArrayLength() == 0)
            {
                // No case for the mode to choose between: the default (or nothing) runs in either mode (FR-010).
                context.Warning(SwitchModeAtRunTime,
                    "The switch mode is set by an expression, but the switch has no cases, so the mode decides nothing and is no longer evaluated. An Elsa 3 mode value that could not be converted to a mode faulted this switch; in Elsa 4 it does not.",
                    "No action is needed unless the workflow relied on an invalid mode faulting the switch.",
                    modeProperty);
                modeScript = null;
            }
            else
            {
                // Each case reads the mode itself, so the one Elsa 4 Switch runs as MatchAny (FR-001, FR-002).
                matchAny = true;
            }
        }

        if (!hasCases)
        {
            if (matchAny)
                context.Node.StructureFields[ModeField] = MatchAnyMode;
            return ValueTask.CompletedTask;
        }

        var labels = new HashSet<string>(StringComparer.Ordinal);
        context.Node.SourceNames["cases"] = casesProperty;
        // An arrow function has no 'this' or 'arguments' of its own, so the expression rewriter still sees, and refuses, a
        // condition's top-level use of either (#6435).
        var script = new StringBuilder("(() => {");
        var guarded = new List<(string Property, string Condition)>();
        var failed = false;
        var index = 0;
        foreach (var @case in cases.EnumerateArray())
        {
            var caseIndex = $"[{index}]";
            var caseId = $"case-{index}";
            var label = @case.TryGetProperty("label", out var labelElement) && labelElement.ValueKind == JsonValueKind.String
                ? labelElement.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(label) || !labels.Add(label))
            {
                context.Error(UnsupportedMode,
                    string.IsNullOrWhiteSpace(label)
                        ? $"Switch case {index} has no label. Elsa 4 tells the cases of a switch apart by their labels, so every case needs one."
                        : $"Switch label '{label}' is used by more than one case; Elsa 4 requires distinct case labels.",
                    "In Elsa 3, give every case of this switch a label of its own, different from the other labels, and run the migration again.",
                    casesProperty,
                    caseIndex);
                failed = true;
                index++;
                continue;
            }

            if (!TryCondition(@case, out var condition, out var reason))
            {
                context.Error(UnsupportedMode,
                    matchAny
                        ? $"The condition of switch case '{label}' {reason}, so it cannot become an Elsa 4 case condition."
                        : $"The condition of switch case '{label}' {reason}, so the conversion cannot use it to choose the case.",
                    "In Elsa 3, write the case condition as a JavaScript expression, such as 'getAcmeTotal() > 100', or as a script that ends with its value or with a return, and run the migration again.",
                    casesProperty,
                    $"{caseIndex}.condition");
                failed = true;
                index++;
                continue;
            }

            var hasActivity = @case.TryGetProperty("activity", out var activity) && activity.ValueKind == JsonValueKind.Object;
            if (matchAny)
            {
                // The condition is read with JavaScript truthiness, as the MatchFirst value script reads it, so both
                // modes select the same cases; the Elsa 4 condition input needs a Boolean, never null.
                var property = ConditionProperty(caseId);
                if (modeScript is not null)
                    guarded.Add((property, condition)); // composed once every case's condition is known
                else
                    context.SetProperty(property, condition is "true" or "false"
                        ? Elsa3TypedValues.CreateLiteral("Boolean", JsonValue.Create(condition == "true"))
                        : Elsa3TypedValues.CreateExpression("Boolean", "JavaScript", $"!!{condition}"));
                if (hasActivity)
                {
                    context.AddChild(CaseSlot, label, activity, $"{context.Node.JsonPath}.{casesProperty}[{index}].activity");
                    context.Node.Slots[^1] = context.Node.Slots[^1] with { ItemId = caseId, ConditionProperty = property };
                }
                else
                    context.Node.Slots.Add(new Elsa3SlotChild(CaseSlot, label, null, caseId, property));
                index++;
                continue;
            }

            // One case per line, so no case's source can reach into the next.
            script.Append("\n  if (").Append(condition).Append(") { return ").Append(JsonSerializer.Serialize(label)).Append("; }");
            if (hasActivity)
            {
                context.AddChild(CaseSlot, label, activity, $"{context.Node.JsonPath}.{casesProperty}[{index}].activity");
                context.Node.Slots[^1] = context.Node.Slots[^1] with { ItemId = caseId };
            }
            else
            {
                context.Node.Slots.Add(new Elsa3SlotChild(CaseSlot, label, null, caseId));
            }
            index++;
        }

        if (matchAny)
        {
            context.Node.StructureFields[ModeField] = MatchAnyMode;
            if (modeScript is not null && !failed)
            {
                var conditions = guarded.Select(item => item.Condition).ToArray();
                for (var position = 0; position < guarded.Count; position++)
                    context.SetProperty(guarded[position].Property, Elsa3TypedValues.CreateExpression("Boolean", "JavaScript",
                        ModeGuardedCondition(context, modeScript, conditions, position)));
                context.Warning(SwitchModeAtRunTime,
                    "The switch mode is set by an expression. Elsa 4 fixes a switch's mode at publish, so the switch runs as MatchAny and each case's condition reads the mode: under MatchFirst a case is taken only when it is the first whose condition holds. Every case evaluates the mode and all case conditions, so they are read once per case rather than once, and must give the same result each time. A mode other than MatchFirst, MatchAny, 0, 1, null or undefined faults the switch before any case runs.",
                    "No action is needed when the mode and the case conditions only read values. Move any side effect (such as a variable write) or changing value (such as a random number or the clock) out of them.",
                    modeProperty);
            }
            return ValueTask.CompletedTask;
        }

        script.Append("\n  return null;\n})()");
        if (labels.Count > 0)
            context.SetProperty(ValueKey, Elsa3TypedValues.CreateExpression("String", "JavaScript", script.ToString()));
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Spec 1246 FR-002 to FR-005: one case's Elsa 4 condition when the Elsa 3 mode is an expression. In Elsa 3's order it
    /// first evaluates the mode (an input, evaluated before the activity runs), reading it as Elsa 3 converted it to its
    /// enum and faulting on any other value, then every case condition in case order. Under MatchAny the case is taken
    /// when its own condition holds; under MatchFirst only when it is the first case whose condition holds. Each source
    /// sits on its own line, so none can reach into the next. Arrow functions keep the expression rewriter's top-level
    /// <c>this</c> and <c>arguments</c> refusals in force.
    /// </summary>
    private static string ModeGuardedCondition(Elsa3RewriteContext context, string modeScript, IReadOnlyList<string> conditions, int position)
    {
        // A JavaScript string literal of the message's start; the serializer escapes any quote or line break in the name.
        var prefix = JsonSerializer.Serialize($"Switch '{(string.IsNullOrWhiteSpace(context.Activity.Name) ? context.Activity.Id : context.Activity.Name)}' has mode ");
        // The helper names carry a '$elsa3' prefix no Elsa 3 script plausibly uses, so they hide no name of the author's.
        var script = new StringBuilder("(() => {\n  const $elsa3SwitchMode = (() => {\n")
            .Append(modeScript)
            .Append("\n  })();\n")
            .Append("  const $elsa3SwitchModeName = typeof $elsa3SwitchMode === 'string' ? $elsa3SwitchMode.trim().toLowerCase() : $elsa3SwitchMode;\n")
            .Append("  const $elsa3SwitchMatchesAny = $elsa3SwitchModeName === 1 || $elsa3SwitchModeName === '1' || $elsa3SwitchModeName === 'matchany';\n")
            .Append("  if (!$elsa3SwitchMatchesAny && !($elsa3SwitchModeName === undefined || $elsa3SwitchModeName === null || $elsa3SwitchModeName === 0 || $elsa3SwitchModeName === '0' || $elsa3SwitchModeName === 'matchfirst')) {\n")
            // A string shows quoted; any other value as String() gives it (NaN, a symbol, a BigInt), never a throw.
            .Append("    let $elsa3Shown;\n")
            .Append("    try { $elsa3Shown = typeof $elsa3SwitchMode === 'string' ? JSON.stringify($elsa3SwitchMode) : String($elsa3SwitchMode); } catch (error) { $elsa3Shown = 'of type ' + typeof $elsa3SwitchMode; }\n")
            .Append("    throw new Error(").Append(prefix)
            .Append(" + $elsa3Shown + '; the mode must be MatchFirst, MatchAny, 0, 1, null or undefined.');\n  }\n")
            .Append("  const $elsa3SwitchMatches = [\n");
        foreach (var condition in conditions)
            script.Append("    !!").Append(condition).Append(",\n");
        return script.Append("  ];\n")
            .Append("  return $elsa3SwitchMatchesAny ? $elsa3SwitchMatches[").Append(position)
            .Append("] : $elsa3SwitchMatches.indexOf(true) === ").Append(position).Append(";\n})()").ToString();
    }

    /// <summary>
    /// A JavaScript mode as the body of a function returning Elsa 3's mode value: a script's completion value, its last
    /// expression, gets a <c>return</c>; a trailing <c>return</c> stays. Any other trailing statement could carry a
    /// completion value a return cannot reproduce, as the expression rewriter refuses it (spec 247 research R-1). An empty
    /// script returned nothing, which Elsa 3 read as MatchFirst.
    /// </summary>
    private static bool TryModeScript(JsonElement mode, out string? body, out string reason)
    {
        body = null;
        if (!Elsa3TypedValues.TryGetExpression(mode, out var type, out var expression))
        {
            reason = "has a shape the converter does not recognise";
            return false;
        }

        if (!string.Equals(type, "JavaScript", StringComparison.OrdinalIgnoreCase))
        {
            reason = $"is a '{type}' expression, and only JavaScript or a literal is converted";
            return false;
        }

        if (expression.ValueKind != JsonValueKind.String)
        {
            reason = "is JavaScript whose source is not text";
            return false;
        }

        return Elsa3JavaScriptBodies.TryReturningBody(expression.GetString() ?? string.Empty, out body, out reason);
    }

    /// <summary>
    /// The case condition as JavaScript source. Elsa 3 exports a case condition as a bare expression
    /// <c>{ type, value }</c>, unlike the typed-value shape <c>{ typeName, expression: { type, value } }</c> of an activity
    /// property; both are read. An absent condition, or one with no or blank source, is false, as Elsa 3 evaluated it. Any other
    /// shape is refused rather than read as false (#5789).
    /// </summary>
    private static bool TryCondition(JsonElement @case, out string condition, out string reason)
    {
        condition = "false";
        reason = string.Empty;
        if (!@case.TryGetProperty("condition", out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return true;

        // Elsa 3 deserializes a case condition into an expression object; a bare JSON scalar is no shape it wrote.
        if (value.ValueKind != JsonValueKind.Object)
        {
            reason = "has a shape the converter does not recognise";
            return false;
        }

        if (IsBareExpression(value))
            value = Wrap(value);

        if (Elsa3TypedValues.TryGetLiteral(value, out var literal))
        {
            // An empty literal (blank, null, [] or {}) is unset, so false, as before; otherwise only true or false.
            if (Elsa3TypedValues.IsEmptyLiteral(literal))
                return true;
            if (bool.TryParse(literal!.Trim(), out var flag))
            {
                condition = flag ? "true" : "false";
                return true;
            }

            reason = "is a literal that is neither true nor false";
            return false;
        }

        if (Elsa3TypedValues.TryGetExpression(value, out var type, out var expression))
        {
            if (!string.Equals(type, "JavaScript", StringComparison.OrdinalIgnoreCase))
            {
                reason = $"is a '{type}' expression, and only JavaScript or a literal is converted";
                return false;
            }

            if (expression.ValueKind != JsonValueKind.String)
            {
                reason = "is a JavaScript expression whose source is not text";
                return false;
            }

            return TryConditionExpression(expression.GetString() ?? string.Empty, out condition, out reason);
        }

        if (HasNoExpressionValue(value))
            return true;

        reason = "has a shape the converter does not recognise";
        return false;
    }

    /// <summary>The bare Elsa 3 expression <c>{ type, value }</c> of a case condition.</summary>
    private static bool IsBareExpression(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object &&
        !value.TryGetProperty("expression", out _) &&
        value.TryGetProperty("type", out var type) &&
        type.ValueKind == JsonValueKind.String;

    private static JsonElement Wrap(JsonElement bare) =>
        JsonSerializer.SerializeToElement(new JsonObject { ["expression"] = JsonNode.Parse(bare.GetRawText()) });

    /// <summary>
    /// A known condition shape that carries no source: a null expression, or an expression whose value is null or
    /// missing. Elsa 3 evaluated it to a falsy result.
    /// </summary>
    private static bool HasNoExpressionValue(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty("expression", out var expression) &&
        (expression.ValueKind == JsonValueKind.Null || HasNoSource(expression));

    private static bool HasNoSource(JsonElement expression) =>
        expression.ValueKind == JsonValueKind.Object &&
        expression.TryGetProperty("type", out var type) &&
        type.ValueKind == JsonValueKind.String &&
        (!expression.TryGetProperty("value", out var source) || source.ValueKind == JsonValueKind.Null);

    /// <summary>
    /// The case condition as one JavaScript expression. A single expression is taken without its statement terminator or
    /// trailing comment, which would otherwise break the combined script. Anything else is a script body (#6318): Elsa 3
    /// ran every JavaScript expression as a script whose value was its top-level <c>return</c> or its last expression,
    /// so the body becomes a function returning that value (<see cref="Elsa3JavaScriptBodies.TryReturningBody"/>, as a
    /// JavaScript mode does, spec 1246) and the condition is its call. The body sits on its own lines, so a trailing
    /// comment cannot reach the closing brace. The function is an arrow function, so it adds no <c>this</c> or
    /// <c>arguments</c> of its own: the body reads them as a single-expression condition in the same place does.
    /// </summary>
    private static bool TryConditionExpression(string source, out string condition, out string reason)
    {
        condition = "false";
        Script parsed;
        try
        {
            parsed = new Parser(new ParserOptions { AllowReturnOutsideFunction = true }).ParseScript(source);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            reason = "could not be parsed as JavaScript";
            return false;
        }

        reason = string.Empty;
        switch (parsed.Body)
        {
            // An empty source, or one holding only comments, evaluated to undefined in Elsa 3: false.
            case []:
                return true;
            case [ExpressionStatement statement]:
                condition = $"({source[statement.Expression.Start..statement.Expression.End]})";
                return true;
            // The commonest script body, a lone return of a value, reads as the expression it returns.
            case [ReturnStatement { Argument: { } returned }]:
                condition = $"({source[returned.Start..returned.End]})";
                return true;
        }

        if (!Elsa3JavaScriptBodies.TryReturningBody(source, out var body, out reason))
            return false;
        condition = $"(() => {{\n{body}\n}})()";
        return true;
    }
}
