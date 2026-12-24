using System.Collections;
using System.Reflection;
using System.Text.Json;
using Acornima;
using Acornima.Ast;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Primitives.Models;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Internal;
using Elsa3.Models;
using Fluid;
using static Elsa3.Mapping.Services.Elsa3JavaScriptSyntax;

namespace Elsa3.Mapping.Services;

/// <summary>
/// Rewrites the narrowly supported Elsa 3 ambient expression surface into a portable expression.
/// All semantic decisions are made from a language syntax tree. Source edits use parser-provided
/// JavaScript ranges or a Liquid-aware token scanner, never regular expressions.
/// <para>
/// A converted JavaScript source is checked last by the shared .NET-usage analysis (spec 1223 FR-016, FR-017), with
/// the values the conversion knows were live .NET objects in Elsa 3; a refusal is <c>VF-IMP-012</c>. Local date and time
/// follows the converter's date interpretation (FR-021 to FR-024, FR-034).
/// </para>
/// </summary>
/// <param name="dotNetUsage">The default JavaScript strategy's .NET-usage analysis.</param>
/// <param name="options">The converter's settings; the default refuses zone-dependent date usage.</param>
/// <param name="hostFunctions">
/// The host's registered JavaScript functions: a call to an Elsa 3 global becomes a call to the prefixed host function
/// whose member name is that global, <c>lookupCustomer()</c> to <c>acme.lookupCustomer()</c> (#5664). No declaration maps
/// them: the name after the namespace prefix is the match.
/// </param>
public sealed class Elsa3ExpressionRewriter(
    IJavaScriptDotNetUsageAnalyzer dotNetUsage,
    Elsa3ConversionOptions? options = null,
    IEnumerable<JavaScriptHostFunctionDeclaration>? hostFunctions = null)
{
    private readonly Elsa3ConversionOptions _options = Validated(options ?? new());

    /// <summary>Each member name of a prefixed host function, with the host functions that carry it, in name order.</summary>
    private readonly IReadOnlyDictionary<string, string[]> _replacedGlobals = (hostFunctions ?? [])
        .Select(declaration => (replaced: MemberName(declaration.Name), declaration.Name))
        .Where(item => item.replaced is not null)
        .GroupBy(item => item.replaced!, StringComparer.Ordinal)
        .ToDictionary(
            group => group.Key,
            group => group.Select(item => item.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            StringComparer.Ordinal);

    /// <summary>The name after a host function's namespace prefix (<c>lookupCustomer</c> in <c>acme.lookupCustomer</c>), or null for an unprefixed built-in.</summary>
    private static string? MemberName(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[(dot + 1)..] : null;
    }

    /// <summary>
    /// What to do about a call to a function neither Elsa 4 nor a registered host function provides (VF-IMP-005). Elsa 4
    /// host functions carry a namespace prefix (ADR 0045 §5 D-5, spec 1223 FR-027), so an Elsa 3 custom function rebuilt for
    /// Elsa 4 matches the host function whose name after the prefix is the Elsa 3 name.
    /// </summary>
    internal static string UndeclaredFunctionGuidance(string name) =>
        $"{RebuiltFunctionGuidance(name)} {InjectedScriptGuidance(name)} " +
        "Otherwise compute the value with JavaScript or an Elsa 4 built-in function, or in an activity, in the Elsa 3 workflow before import. " +
        $"When '{name}' is declared nowhere (no variable, input, host function or library has that name), the script failed in Elsa 3 whenever this line ran, with '{name} is not defined'. " +
        "The migration cannot know what the line was meant to do: ask the workflow's author, and then remove or replace the call in the Elsa 3 script (the 'expression.value' this finding's path names). Do not guess a replacement.";

    /// <summary>How a host that rebuilt an Elsa 3 function for Elsa 4 gets its calls converted (#5664).</summary>
    private static string RebuiltFunctionGuidance(string name) =>
        $"If the host rebuilt '{name}' for Elsa 4, register a host function named '<prefix>.{name}' (for example 'acme.{name}') " +
        "under one namespace only; the converter then rewrites the call.";

    /// <summary>
    /// The route for a function that was never .NET code: plain JavaScript the Elsa 3 host ran in every engine (spec 1252).
    /// A registered host function gets JSON copies of its arguments, so it cannot stand in for a function that reports
    /// by changing its argument; a library function runs on the script's own objects.
    /// </summary>
    private static string InjectedScriptGuidance(string name) =>
        $"If '{name}' came from a JavaScript text the Elsa 3 host ran in every script engine, add that text to the Elsa 4 host as a " +
        "JavaScript library under a namespace you choose (the 'Libraries' setting of the 'JavaScriptJintEngine' feature; " +
        "a library holds function declarations only); " +
        $"the converter then rewrites the call to '<namespace>.{name}'.";

    /// <summary>
    /// What to do about an undeclared global used as a function value rather than in a direct call: <c>name.call(…)</c>,
    /// a tagged template, a callback (<c>items.map(name)</c>), an alias. An object use has <see cref="ObjectUseGuidance"/>.
    /// The converter rewrites only a direct call <c>name(…)</c> to a registered host function (#5664), so this guidance
    /// promises no rewrite.
    /// </summary>
    /// <summary>What to change when a script reads a name nothing declares: the spelling, or the missing quotes.</summary>
    private static string UndeclaredNameGuidance(string name, string? nearest) =>
        "Elsa 3 looked a name up only when the line that uses it ran, so a misspelt name failed there, or never ran; Elsa 4 resolves every name before the workflow can be published. " +
        "In Elsa 3, make the name one the script can resolve, then run the migration again. Choose by what the script means. " +
        (nearest is null
            ? $"(1) A variable of the script: write '{name}' as the script declares it (JavaScript names are case-sensitive)."
            : $"(1) A variable of the script: the script declares '{nearest}', so write '{nearest}' where it has '{name}' (JavaScript names are case-sensitive).") +
        " Before: 'var acmeErrors = []; return { errors: acmeerrors };'. After: 'var acmeErrors = []; return { errors: acmeErrors };'." +
        $" (2) A text value: put it in quotes. Before: 'acmeItems.filter(item => {name} in item)'. After: 'acmeItems.filter(item => '{name}' in item)'." +
        $" (3) A workflow variable or input: read it with its accessor, for example 'getAcmeOrder()' or 'getVariable('AcmeOrder')'." +
        " Check which of these the script means before changing it: they give different values.";

    private static string ValueUseGuidance(string name) =>
        $"A host function registered as '<prefix>.{name}' (for example 'acme.{name}') replaces only direct calls '{name}(...)'; " +
        $"the converter does not rewrite '{name}' used as an object or a value. In the Elsa 3 workflow, call '{name}(...)' directly, " +
        "or compute the value with JavaScript or an Elsa 4 built-in function, or in an activity, before import.";

    /// <summary>
    /// What to do about an undeclared global used as an object: a member root (<c>myLib.format(1)</c>) or a <c>new</c>
    /// target. Elsa 4 host functions are functions, not objects, so no host function stands in for the object; each member
    /// the workflow needs becomes its own host function, called directly.
    /// </summary>
    private static string ObjectUseGuidance(string name, string? member)
    {
        var example = member is null
            ? string.Empty
            : $" (for example 'acme.{name}{char.ToUpperInvariant(member[0])}{member[1..]}' for '{name}.{member}')";
        return $"Elsa 4 host functions are functions, not objects: no host function stands in for '{name}' used as an object " +
               "(a member root or a 'new' target), and the converter rewrites only direct calls. Register each member the workflow " +
               $"needs as its own prefixed host function{example} and call it directly in the Elsa 3 workflow, " +
               "or compute the value with JavaScript or an Elsa 4 built-in function, or in an activity, before import.";
    }

    /// <summary>
    /// What to do about a refused call to a name no host function can take over (a standard JavaScript global, a CLR
    /// global): registering a host function of that member name would not change the result.
    /// </summary>
    private const string UnmatchableFunctionGuidance =
        "An Elsa 4 script cannot call this function, and no function registered on the Elsa 4 host can take its place. " +
        "In Elsa 3, compute the value another way: with plain JavaScript, with an Elsa 4 built-in function, or in an activity whose result the script reads. Then run the migration again.";

    private static Elsa3ConversionOptions Validated(Elsa3ConversionOptions options)
    {
        options.Validate();
        return options;
    }

    /// <summary>How Elsa 3 local date and time is read (spec 1223 FR-034).</summary>
    public Elsa3DateInterpretation DateInterpretation => _options.DateInterpretation;

    /// <summary>The Elsa 3 server's IANA zone under <see cref="Elsa3DateInterpretation.SourceTimeZone"/>.</summary>
    public string? SourceTimeZone => _options.SourceTimeZone;

    /// <summary>Reuses the mutation-only pass when another lowering depends on captures remaining unchanged.</summary>
    internal bool ScriptMayWriteVariables(string source, Func<Elsa3AmbientReference, Elsa3ExpressionParameterResolution> resolve)
    {
        try
        {
            var script = new Parser(new ParserOptions { AllowReturnOutsideFunction = true }).ParseScript(source);
            // Count a loop value too: replacing a later read with its loop slot must not discard a legacy write.
            var analyzer = new JavaScriptAnalyzer(resolve) { Mode = Elsa3JavaScriptMode.Expression, Source = source, ReplacedGlobals = _replacedGlobals, Guids = new Elsa3GuidFlow(script) };
            analyzer.CollectReassignedNames(script);
            return analyzer.ReusableScriptMayWrite(script);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            return true;
        }
    }

    /// <summary>
    /// The variable writes a JavaScript source makes, for the spec 1245 FR-010 other-writer check: a generated setter
    /// (<c>set{Name}(…)</c>), <c>setVariable</c> with a literal or a computed name, and an assignment, update or delete of a
    /// variable or one of its members read through <c>variables.X</c>, <c>variables[expr]</c>, <c>getVariable(…)</c> or
    /// <c>get{Name}()</c>. A source that does not parse yields nothing: its conversion is refused anyway.
    /// </summary>
    internal static IReadOnlyList<Elsa3ScriptVariableWrite> FindVariableWrites(string source)
    {
        Script script;
        try
        {
            script = new Parser(new ParserOptions { AllowReturnOutsideFunction = true }).ParseScript(source);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            return [];
        }

        var writes = new List<Elsa3ScriptVariableWrite>();
        var pending = new Stack<Node>();
        pending.Push(script);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            switch (node)
            {
                case CallExpression { Callee: Identifier { Name: "setVariable" } } setVariable:
                    writes.Add(setVariable.Arguments.Count > 0 && setVariable.Arguments[0] is Literal { Value: string literal }
                        ? new(Elsa3ScriptWriteKind.VariableName, literal)
                        : new(Elsa3ScriptWriteKind.Computed, null));
                    break;
                case CallExpression { Callee: Identifier { Name: { Length: > 3 } setter } } when setter.StartsWith("set", StringComparison.Ordinal):
                    writes.Add(new(Elsa3ScriptWriteKind.Setter, setter[3..]));
                    break;
                case AssignmentExpression assignment:
                    AddTarget(assignment.Left);
                    break;
                case UpdateExpression update:
                    AddTarget(update.Argument);
                    break;
                case UnaryExpression { Operator: Operator.Delete } delete:
                    AddTarget(delete.Argument);
                    break;
            }

            foreach (var child in node.ChildNodes)
                pending.Push(child);
        }

        return writes;

        void AddTarget(Node target)
        {
            // The member read on the variable itself, and the variable read below it.
            MemberExpression? first = null;
            var current = target;
            while (current is MemberExpression member)
            {
                first = member;
                current = member.Object;
            }

            switch (current)
            {
                case Identifier { Name: "variables" } when first is not null:
                    writes.Add(first.Computed
                        ? first.Property is Literal { Value: string literal } ? new(Elsa3ScriptWriteKind.VariableName, literal) : new(Elsa3ScriptWriteKind.Computed, null)
                        : new(Elsa3ScriptWriteKind.VariableName, ((Identifier)first.Property).Name));
                    break;
                case CallExpression { Callee: Identifier { Name: "getVariable" } } getVariable when first is not null:
                    writes.Add(getVariable.Arguments.Count > 0 && getVariable.Arguments[0] is Literal { Value: string name }
                        ? new(Elsa3ScriptWriteKind.VariableName, name)
                        : new(Elsa3ScriptWriteKind.Computed, null));
                    break;
                case CallExpression { Callee: Identifier { Name: { Length: > 3 } getter }, Arguments.Count: 0 } when first is not null &&
                                                                                                         getter.StartsWith("get", StringComparison.Ordinal):
                    writes.Add(new(Elsa3ScriptWriteKind.Accessor, getter[3..]));
                    break;
            }
        }
    }

    /// <summary>
    /// What to change in the Elsa 3 workflow when an expression assigns a value: Elsa 4 expressions are pure. In Elsa 3
    /// terms, because the engineer edits the Elsa 3 workflow.
    /// </summary>
    private const string MutationGuidance =
        "Move the assignment into a Set Variable activity, or into a Run JavaScript activity, whose script can set variables, in the Elsa 3 workflow. " +
        "Put the new activity directly before this one: Elsa 3 made the assignment when this activity started, so the new activity has to run before this activity and before everything that reads the variable after it. " +
        "An input a loop evaluates again for every pass (the condition of a While) made the assignment before every pass: there, put the new activity before the loop and also at the end of the loop's body. " +
        "When nothing reads the variable after this point, delete the assignment instead.";

    /// <summary>
    /// What Elsa 3 did with a change to a list, and the change that keeps it. Every finding about a changed value
    /// says this in the same words, so two findings on one script never give two answers.
    /// </summary>
    internal const string ListChangeRule =
        "A change to a list (a push, an assigned element): Elsa 3 handed every list to the script as a copy, at any depth, so the workflow never kept such a change. " +
        "When the script reads the list itself into a local ('const items = getAcmeItems(); items.push(item);'), the rest of that script saw the change: " +
        "keep that with a local copy ('const items = [...getAcmeItems()]; items.push(item);') and do not write the list back. " +
        "When the list is a member of an object ('getAcmeOrder().errors.push(item)', or 'var order = getAcmeOrder(); order.errors.push(item); return order;'), " +
        "Elsa 3 handed the member as a new copy on every read, so not even that script saw the push, and the returned order came without it: remove that push, because on a copy of the object it would take effect. " +
        "A member that is assigned ('getAcmeOrder().errors = [...]') is a change to the object, which Elsa 3 kept.";

    /// <summary>
    /// #5894: an input expression changes a value it read from a variable. Elsa 3 handed scripts an object variable live,
    /// so the change reached the variable, and an array variable as a copy, so it did not; both are usually declared
    /// <c>Object</c>, so the converter cannot tell them apart, and Elsa 4 faults on either (VF-BIND-001). The guidance
    /// therefore names both cases.
    /// </summary>
    internal static readonly Elsa3ExpressionRewriteIssue InputChangesReadValueIssue = new(
        Elsa3ImportDiagnosticCodes.InputChangesVariable,
        "JavaScript in an input changes a value it read from a variable (for example 'var order = getOrder(); order.status = ...', " +
        "'delete order[key]' or 'items.push(item)'). An Elsa 4 input expression only reads, so the converted workflow would fault " +
        "with VF-BIND-001 when the input is evaluated.",
        "Elsa 3 handed an object variable to the script live, so the change also reached the variable; it handed an array variable " +
        "as a copy, so the variable stayed as it was. Both are usually declared as Object, so the converter refuses either. " +
        "In the Elsa 3 workflow, if later steps rely on the change, move it into a Run JavaScript step before this input, which can " +
        "set variables. Otherwise change a local copy and leave the variable as it is: 'items.slice()' for an array, " +
        "'Object.assign({}, order)' for an object, or 'JSON.parse(JSON.stringify(value))' for either when the change reaches " +
        "a nested member or an array element. " +
        ListChangeRule);

    /// <summary>
    /// An input expression changes a value it read from a workflow input. Elsa 3 kept the change on the input's value
    /// (an object was handed live); an Elsa 4 expression reads the input as a copy and nothing checks it afterwards, so
    /// the change would be lost silently.
    /// </summary>
    internal static readonly Elsa3ExpressionRewriteIssue InputChangesWorkflowInputIssue = new(
        Elsa3ImportDiagnosticCodes.InputChangesVariable,
        "JavaScript changes a value it read from a workflow input (for example 'var meta = getAcmeMeta(); meta.orderId = ...'). " +
        "Elsa 3 handed an object input to the script live in most cases, so the change stayed on the input and every later read of it saw the change. " +
        "An Elsa 4 expression or script gets its own copy of the input: the change is gone when it ends, and nothing reports it at run time.",
        "In the Elsa 3 workflow, edit this script (the 'expression.value' this finding's path names) and run the migration again. " +
        "When nothing after this activity reads the changed member from the input, change a copy; the value this script returns still holds the change. " +
        "Before: 'var meta = getAcmeMeta(); meta.orderId = getAcmeOrderId(); return { meta: meta };'. " +
        "After: 'var meta = Object.assign({}, getAcmeMeta()); meta.orderId = getAcmeOrderId(); return { meta: meta };' " +
        "('getAcmeLines().slice()' for a list, 'JSON.parse(JSON.stringify(value))' when the change reaches a nested member). " +
        "When a later activity does rely on the change: add a variable of type Object, give it the changed value in a Set Variable before this activity " +
        "('return Object.assign({}, getAcmeMeta(), { orderId: getAcmeOrderId() });'), and read that variable here and in the later activities in place of the input. " +
        "Check: search the workflow for other reads of the same input ('getAcmeMeta()') after this activity; each one saw the change in Elsa 3. " +
        "A list was handed to the script as a copy in Elsa 3, at any depth, so a change to a list itself was never kept; the converter cannot tell a list from an object, and refuses either. " +
        "For a list that is a member ('var meta = getAcmeMeta(); meta.tags.push(...); return meta;') the push had no effect at all in Elsa 3, also not on the value the script returned: remove that line to keep the behaviour, since on a copy it would take effect. " +
        "An input that Elsa 3 held as a parsed JSON element was rebuilt on every read as well, so its change was not kept either; the export does not show which form an input had, so check what the later readers got in Elsa 3 when in doubt.");

    /// <summary>
    /// What to change when an input expression writes a variable (spec 1231 FR-033): Elsa 4 input expressions only read,
    /// and a Run JavaScript script is where a step writes variables (its setters convert there).
    /// </summary>
    private const string VariableWriteGuidance =
        "Move the assignment into a Set Variable activity, or into a Run JavaScript activity, whose script can set variables, in the Elsa 3 workflow. " +
        "Put the new activity directly before this one: Elsa 3 made the assignment when this activity started, so the new activity has to run before this activity and before everything that reads the variable after it. " +
        "An input a loop evaluates again for every pass (the condition of a While) made the assignment before every pass: there, put the new activity before the loop and also at the end of the loop's body. " +
        "When nothing reads the variable after this point, delete the assignment instead.";

    public Elsa3ExpressionRewriteResult Rewrite(
        string language,
        string source,
        TypeReference resultType,
        Func<Elsa3AmbientReference, Elsa3ExpressionParameterResolution> resolve) =>
        Rewrite(language, source, resultType, resolve, Elsa3JavaScriptMode.Expression);

    /// <param name="mode">
    /// <see cref="Elsa3JavaScriptMode.Expression"/>: the result is one expression, as Elsa 4 evaluates it; a statement
    /// form is wrapped in a function returning its completion value (plan D-15). Source values are preserved;
    /// the workflow's pinned null and undefined policies govern the durable boundary (spec 1232 FR-023).
    /// <see cref="Elsa3JavaScriptMode.Script"/>: a RunJavaScript body, whose completion value becomes a <c>return</c>
    /// (plan D-16).
    /// </param>
    /// <param name="scriptOutcomes">
    /// Script mode: the RunJavaScript node's Elsa 3 possible outcomes, so <c>setOutcome</c> / <c>setOutcomes</c> can be
    /// converted to the returned <c>complete(result, outcomes)</c> form (spec 1208 FR-027). Without it the setters are refused.
    /// </param>
    /// <param name="reusableWorkflow">
    /// Script mode: the script runs in a reusable workflow's body. It writes the body's own variables as any script does
    /// (spec 1241), but not the reusable workflow's inputs, which Elsa 3 held as local variables, nor running-workflow
    /// state from a script (spec 1234 FR-011): a body changes it with a Correlate, Set Name or Set Output node (spec 1244).
    /// </param>
    public Elsa3ExpressionRewriteResult Rewrite(
        string language,
        string source,
        TypeReference resultType,
        Func<Elsa3AmbientReference, Elsa3ExpressionParameterResolution> resolve,
        Elsa3JavaScriptMode mode,
        Elsa3ScriptOutcomeContext? scriptOutcomes = null,
        bool reusableWorkflow = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(resultType);
        ArgumentNullException.ThrowIfNull(resolve);

        return language switch
        {
            var value when value.Equals("JavaScript", StringComparison.OrdinalIgnoreCase) =>
                RewriteCheckedJavaScript(source, resultType, resolve, mode, scriptOutcomes, reusableWorkflow),
            var value when value.Equals("Liquid", StringComparison.OrdinalIgnoreCase) =>
                RewriteLiquid(source, resultType, resolve),
            _ => Elsa3ExpressionRewriteResult.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.UnsupportedShape,
                $"This expression is written in '{language}'. Of the expression languages with code in them, the converter converts only JavaScript and Liquid.",
                "In Elsa 3, write the expression in JavaScript or Liquid, or replace it with a fixed value, and run the migration again. " +
                "For example, a calculation on variable 'AcmeTotal' becomes the JavaScript expression 'getAcmeTotal() * 2'.")),
        };
    }

    private Elsa3ExpressionRewriteResult RewriteCheckedJavaScript(
        string source,
        TypeReference resultType,
        Func<Elsa3AmbientReference, Elsa3ExpressionParameterResolution> resolve,
        Elsa3JavaScriptMode mode,
        Elsa3ScriptOutcomeContext? scriptOutcomes,
        bool reusableWorkflow)
    {
        var rewritten = RewriteJavaScript(source, resultType, resolve, mode, scriptOutcomes, reusableWorkflow, out var analyzer);
        if (analyzer is null)
            return rewritten;

        var result = CheckStrictMode(rewritten, mode);

        // Spec 1223 FR-016 to FR-018: the converted source, with the values that were live .NET objects in Elsa 3. It runs
        // on every path, a refusal on another ground too: a .NET type read as a global (new Uri(…)) is .NET usage, not a
        // custom global, so the refusal lists the other undeclared globals but never the names the analysis flagged as .NET.
        // Where the conversion failed before producing a source, the Elsa 3 source is analyzed. An expression the analysis
        // cannot parse in strict mode (sloppy-only syntax such as the legacy octal 010, refused itself) is analyzed as the
        // sloppy script Elsa 3 parsed, so it gets the same .NET usage, and the same components, as one without that syntax.
        // That last parse always succeeds: it is the parse RewriteJavaScript already made of the Elsa 3 source, or of the
        // converted source Elsa 4 runs.
        var analyzed = rewritten.Succeeded ? rewritten.Definition!.Source : ApplyEdits(source, analyzer.GuidAnalysisEdits);
        var context = new JavaScriptDotNetUsageContext(analyzer.KnownDotNetValues);
        var analysis = dotNetUsage.Analyze(analyzed, scriptBody: mode == Elsa3JavaScriptMode.Script, context);
        if (analysis is null && mode != Elsa3JavaScriptMode.Script)
            analysis = dotNetUsage.Analyze(analyzed, scriptBody: true, context);
        var usages = analysis ?? [];
        var usageRoots = DotNetUsageRoots(analyzed, usages);
        var dotNetRoots = usageRoots.Select(root => root.Flagged).OfType<string>().ToHashSet(StringComparer.Ordinal);

        // Every refusal also lists the undeclared custom globals the script uses (spec 1237 FR-016a), filtered: not the
        // names it writes itself before reading them, none in a with statement's body and none the analysis flagged as .NET.
        var missing = analyzer.ReportableMissingGlobals
            .Where(issue => !(issue.Metadata?.TryGetValue(Elsa3MigrationDiagnosticMetadataKeys.ComponentName, out var name) == true &&
                              dotNetRoots.Contains(name)))
            .ToArray();

        // One problem, one refusal: a .NET usage whose value comes from a name already refused on another ground (an Elsa 3
        // global Elsa 4 does not have, such as DateTime, Guid or Random, or a host function refused as unknown, unapproved
        // or built-in where no host function can take it over), through calls, constructions, member reads and local
        // variables, is not refused again as .NET usage. A listed component is no such refusal: a .NET-style use of its
        // result (lookup(1).Format()) stays .NET usage, whatever host function takes the component over, so it is refused
        // on every path alike, whatever else the script does.
        var refusesDotNet = usageRoots.Any(root => root.Origin is null || !analyzer.RefusedGlobalNames.Contains(root.Origin)) &&
                            !result.Issues.Any(issue => issue.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
        // The analyzer's own message quotes the script, and its position is one in the converted source, not the Elsa 3
        // one, so the refusal names the cause only (spec 1237 FR-019).
        Elsa3ExpressionRewriteIssue[] dotNetIssue = refusesDotNet
            ?
            [
                new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.DotNetMemberUsage,
                    "JavaScript uses a member of a value that was a live .NET object in Elsa 3, a .NET type or a .NET-style member " +
                    "in the script. Elsa 4 values are JSON and have no .NET members.",
                    "Look in the script for a member written the .NET way on a value that comes from a variable, an input or an activity " +
                    "(a method or property whose name starts with a capital letter, such as '.ContainsKey(...)' or '.AddDays(...)'), or for the name of a .NET type. " +
                    "In Elsa 3, replace it with plain JavaScript on the value, or with an Elsa 4 built-in function, and run the migration again. " +
                    "In Elsa 4 the value is plain data: an object, a list, a text, a number or true/false. " +
                    "When JavaScript cannot do the work, do it in an activity and let the script read the activity's result."),
            ]
            : [];

        if (!result.Succeeded)
            return Elsa3ExpressionRewriteResult.Failure(result.Issues.Concat(dotNetIssue).Concat(missing));
        if (dotNetIssue.Length > 0 || missing.Length > 0)
            return Elsa3ExpressionRewriteResult.Failure(dotNetIssue.Concat(missing));

        return result.WithConversionNotes(analyzer.Warnings, analyzer.AppliedDateInterpretation, analyzer.MayAccessNativeCompletion);
    }

    /// <summary>
    /// Per .NET usage in the analyzed source, two names, either null where none.
    /// <c>Flagged</c>: the global name the analysis flagged as .NET, the type a <c>new X(…)</c> constructs, and the static
    /// root of a flagged member access or member call (<c>Uri</c> in <c>Uri.EscapeDataString(s)</c>, <c>lib</c> in
    /// <c>lib.Format(1)</c>). Those are not custom globals to build.
    /// <c>Origin</c>: the name the used value comes from, followed through calls, constructions, member reads and locals
    /// initialised once (<c>Random</c> in <c>new Random(1).Next()</c> and in <c>const r = new Random(); r.Next()</c>,
    /// <c>moment</c> in <c>moment().Format()</c>), so a usage of a value already refused is not refused twice.
    /// </summary>
    private static (string? Flagged, string? Origin)[] DotNetUsageRoots(string source, IReadOnlyList<JavaScriptDotNetUsage> usages)
    {
        if (usages.Count == 0)
            return [];
        var roots = new Dictionary<ExpressionToolingRange, (string? Flagged, string? Origin)>();
        // Each local declared by one declarator: its initializer. A name declared more than once maps to null.
        var initializers = new Dictionary<string, Node?>(StringComparer.Ordinal);
        Node tree;
        try
        {
            tree = new Parser(new ParserOptions { AllowReturnOutsideFunction = true }).ParseScript(source);
        }
        catch (ParseErrorException)
        {
            try
            {
                tree = new Parser().ParseExpression(source);
            }
            catch (ParseErrorException)
            {
                return new (string?, string?)[usages.Count];
            }
        }

        var ranges = usages.Select(usage => usage.Range).ToHashSet();
        CollectInitializers(tree);
        Walk(tree);
        return usages.Select(usage => roots.GetValueOrDefault(usage.Range)).ToArray();

        void CollectInitializers(Node node)
        {
            if (node is VariableDeclarator { Id: Identifier local } declarator)
                initializers[local.Name] = initializers.ContainsKey(local.Name) ? null : declarator.Init;
            foreach (var child in node.ChildNodes)
                CollectInitializers(child);
        }

        void Walk(Node node)
        {
            var range = new ExpressionToolingRange(
                new(Math.Max(0, node.Location.Start.Line - 1), Math.Max(0, node.Location.Start.Column)),
                new(Math.Max(0, node.Location.End.Line - 1), Math.Max(0, node.Location.End.Column)));
            if (ranges.Contains(range) && !roots.ContainsKey(range))
            {
                var flagged = FlaggedRoot(node);
                var origin = Origin(node, new HashSet<string>(StringComparer.Ordinal));
                if (flagged is not null || origin is not null)
                    roots[range] = (flagged, origin);
            }
            foreach (var child in node.ChildNodes)
                Walk(child);
        }

        // A local declared without an initializer, or by more than one declarator, has no known origin. Any other name is
        // taken as written: the global it names (a parameter of that name is not told apart).
        string? Origin(Node node, HashSet<string> followed) => node switch
        {
            Identifier identifier => !initializers.TryGetValue(identifier.Name, out var init) ? identifier.Name
                : init is not null && followed.Add(identifier.Name) ? Origin(init, followed) : null,
            MemberExpression member => Origin(member.Object, followed),
            CallExpression call => Origin(call.Callee, followed),
            NewExpression construction => Origin(construction.Callee, followed),
            ChainExpression chain => Origin(chain.Expression, followed),
            _ => null,
        };

        static string? FlaggedRoot(Node node) => node switch
        {
            NewExpression { Callee: Identifier type } => type.Name,
            CallExpression { Callee: MemberExpression callee } => StaticRoot(callee.Object),
            MemberExpression member => StaticRoot(member.Object),
            _ => null,
        };

        static string? StaticRoot(Node node) => node switch
        {
            Identifier identifier => identifier.Name,
            MemberExpression { Computed: false } member => StaticRoot(member.Object),
            _ => null,
        };
    }

    private Elsa3ExpressionRewriteResult RewriteJavaScript(
        string source,
        TypeReference resultType,
        Func<Elsa3AmbientReference, Elsa3ExpressionParameterResolution> resolve,
        Elsa3JavaScriptMode mode,
        Elsa3ScriptOutcomeContext? scriptOutcomes,
        bool reusableWorkflow,
        out JavaScriptAnalyzer? analyzerUsed)
    {
        analyzerUsed = null;
        Script script;
        try
        {
            // Elsa 3 parsed with return allowed outside a function, so `return x` at the top level is its result.
            script = new Parser(new ParserOptions { AllowReturnOutsideFunction = true }).ParseScript(source);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            // The parser's own message and position: without them the author has to find the mistake by eye.
            var reason = exception is ParseErrorException error
                ? $"JavaScript could not be parsed: {error.Description} (line {error.LineNumber}, column {error.Column + 1})."
                : "JavaScript could not be parsed.";
            return Elsa3ExpressionRewriteResult.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.UnsupportedShape,
                reason,
                "Elsa 3 parsed a script only when its activity ran, so a script with a syntax error could sit in a workflow unnoticed; Elsa 4 parses every script before the workflow can be published. " +
                "In Elsa 3, correct the JavaScript at the line and column this finding gives (counted inside the script, from 1), then run the migration again. " +
                "Before: 'return { order: { id: acmeOrder.id; } }' (a ';' inside an object). After: 'return { order: { id: acmeOrder.id } };'. " +
                "Check that the corrected script gives the value the workflow needs: a script that never parsed never ran in Elsa 3, so either its activity failed there or its branch was never reached; when it was never reached and is not needed, removing the activity in Elsa 3 is also correct."));
        }

        var analyzer = new JavaScriptAnalyzer(resolve)
        {
            ReplacedGlobals = _replacedGlobals,
            AllowsOutcomeSetters = mode == Elsa3JavaScriptMode.Script && scriptOutcomes is not null,
            Mode = mode,
            IsReusable = reusableWorkflow,
            TrailingStatement = script.Body.Count > 0 ? script.Body[^1] : null,
            Source = source,
            DateInterpretation = _options.DateInterpretation,
            SourceTimeZone = _options.SourceTimeZone,
            Guids = new Elsa3GuidFlow(script),
        };
        analyzerUsed = analyzer;
        analyzer.CollectReassignedNames(script);
        analyzer.CollectBlockFunctions(script);
        analyzer.Visit(script);
        if (analyzer.Issues.Count > 0)
            return Elsa3ExpressionRewriteResult.Failure(analyzer.Issues);

        // #5894: an input expression that changes a value it read from a variable (var o = getOrder(); o.status = 'Paid',
        // delete o.key, items.push(x)) converts, then faults on its first run with VF-BIND-001, because an Elsa 4 input
        // expression only reads (spec 1228 FR-006a). A direct change (getOrder().status = 'Paid') is refused by the visit
        // above; this pass follows the value through local names, members and branches. It runs on an otherwise clean
        // conversion only: a refused call's effect is unknown, and an unknown effect is never refused as a change.
        if (mode == Elsa3JavaScriptMode.Expression && analyzer.InputChangesReadValue(script))
            return Elsa3ExpressionRewriteResult.Failure(InputChangesReadValueIssue);

        // The same change on a value read from a workflow input does not fault in Elsa 4: an expression and a Run
        // JavaScript script both get a copy of an input, nothing checks it afterwards (a script writes back only its
        // variables), and the change is gone when the evaluation ends. Elsa 3 kept it on the input's value for every
        // later read, so a converted workflow would differ without a word. Refused in both, with the copy that settles it.
        if (analyzer.InputChangesWorkflowInput(script))
            return Elsa3ExpressionRewriteResult.Failure(InputChangesWorkflowInputIssue);

        // Elsa 4 reserves 'complete' in every JavaScript surface, setter or not: a script or expression that declares it
        // would import and then fail draft validation (Scripts/ReservedName, JavaScript/ReservedName), so the import
        // refuses it with the rename up front.
        if (analyzer.DeclaresComplete)
        {
            return Elsa3ExpressionRewriteResult.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                "JavaScript declares its own variable or function named 'complete'. Elsa 4 keeps that name for itself in every script and expression: " +
                "a script chooses its outcomes by ending with 'return complete(result, outcomes)', and the converter turns 'setOutcome' into that form.",
                "In Elsa 3, give the script's own 'complete' another name (for example 'acmeComplete') everywhere the script uses it, and run the migration again."));
        }

        var outcomes = analyzer.CallsOutcomeSetter ? PlanScriptOutcomes(analyzer, scriptOutcomes!) : null;
        if (outcomes is { Issue: { } outcomeIssue })
            return Elsa3ExpressionRewriteResult.Failure(outcomeIssue);
        var selection = outcomes?.SelectionExpression;

        // Elsa 3 evaluated source as a statement script whose completion value is the result. Elsa 4 evaluates an
        // expression as one parenthesized expression and a script as a function body that must return.
        var edits = analyzer.Edits.ToList();
        var body = script.Body;
        var prelude = analyzer.Prelude + (outcomes?.Prelude ?? string.Empty);
        var topLevelReturns = new List<ReturnStatement>();
        CollectTopLevelReturns(script, topLevelReturns);
        if (topLevelReturns.Count > 0)
        {
            // Preserve no value; the workflow's explicit UndefinedAsNull policy owns boundary normalization.
            if (selection is not null)
                foreach (var bare in topLevelReturns.Where(statement => statement.Argument is null))
                    edits.Add(new SourceEdit(bare.Start + "return".Length, bare.Start + "return".Length,
                        $" complete(undefined, {selection})"));

            // A converted setter: every value the script returns carries the pending selection (FR-027).
            if (selection is not null)
            {
                foreach (var returned in topLevelReturns.Where(statement => statement.Argument is not null))
                    AddCompletion(edits, returned.Argument!.Start, returned.Argument.End, selection);
            }

            // Every path ends in a return Elsa 3 would have returned: a trailing return keeps its value, a trailing
            // expression is Elsa 3's completion value and gets a return. Any other trailing statement could carry a
            // completion value that a return cannot reproduce (spec 247 research R-1).
            // A script's lost value only matters when its result is read, which the caller decides (as below).
            // A trailing statement whose every path returns or throws (an if/else with a return in each branch) never
            // completes normally, so it has no completion value to lose: the script's result is always a returned one.
            var preserved = body[^1] is ExpressionStatement || AlwaysReturns(body[^1]);
            if (body[^1] is ExpressionStatement trailing)
            {
                if (selection is not null)
                    AddCompletion(edits, trailing.Start, ExpressionEnd(source, trailing), selection);
                edits.Add(new SourceEdit(trailing.Start, trailing.Start, "return "));
            }

            if (mode == Elsa3JavaScriptMode.Script)
            {
                return Elsa3ExpressionRewriteResult.SuccessReading(analyzer.HasComputedVariableRead, 
                    CreateDefinition("JavaScript", EndScript(prelude + ApplyEdits(source, edits) + FinalCompletion(selection)), resultType, analyzer.Parameters),
                    completionValueLost: !preserved,
                    scriptOutcomes: outcomes?.Conversion);
            }

            if (!preserved)
            {
                return Elsa3ExpressionRewriteResult.Failure(CompletionValueIssue(
                    "JavaScript returns a value on some paths, but ends with a statement (such as an if or a loop) that is neither a return nor an expression and that can finish without returning. On that path Elsa 3 took the value of the last statement that ran as the result; an Elsa 4 expression gives only what it returns."));
            }

            return Elsa3ExpressionRewriteResult.SuccessReading(analyzer.HasComputedVariableRead, CreateDefinition(
                "JavaScript", $"(function () {{\n{prelude}{ApplyEdits(source, edits)}\n}})()", resultType, analyzer.Parameters));
        }

        if (mode == Elsa3JavaScriptMode.Script)
        {
            var hasCompletion = body.Count > 0 && body[^1] is ExpressionStatement;
            if (hasCompletion)
            {
                if (selection is not null)
                    AddCompletion(edits, body[^1].Start, ExpressionEnd(source, (ExpressionStatement)body[^1]), selection);
                edits.Add(new SourceEdit(body[^1].Start, body[^1].Start, "return "));
            }
            return Elsa3ExpressionRewriteResult.SuccessReading(analyzer.HasComputedVariableRead, 
                CreateDefinition("JavaScript", EndScript(prelude + ApplyEdits(source, edits) + FinalCompletion(selection)), resultType, analyzer.Parameters),
                completionValueLost: body.Count > 0 && !hasCompletion,
                scriptOutcomes: outcomes?.Conversion);
        }

        if (body.Count == 0)
        {
            return Elsa3ExpressionRewriteResult.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.UnsupportedShape,
                "The JavaScript holds no statement (it is empty apart from comments), so it gives no value.",
                "In Elsa 3, write the value the expression has to give, for example 'getAcmeTotal()', and run the migration again."));
        }

        if (body[^1] is not ExpressionStatement last)
        {
            return Elsa3ExpressionRewriteResult.Failure(CompletionValueIssue(
                "JavaScript ends with a statement (such as an if, a loop or a declaration) rather than with a value or a return. Elsa 3 took the value of the last statement that ran as the result; an Elsa 4 expression gives only what it returns."));
        }

        if (body.Count == 1 && prelude.Length == 0)
        {
            // One expression, evaluated by Elsa 4 inside parentheses: drop its statement semicolon, and end with a
            // newline when a line comment trails, so the comment cannot swallow the closing parenthesis. Block
            // comments are harmless and kept.
            var end = ExpressionEnd(source, last);
            if (last.End > end)
                edits.Add(new SourceEdit(end, last.End, string.Empty));
            if (source.AsSpan(last.End).Contains("//", StringComparison.Ordinal))
                edits.Add(new SourceEdit(source.Length, source.Length, "\n"));
            return Elsa3ExpressionRewriteResult.SuccessReading(analyzer.HasComputedVariableRead, CreateDefinition("JavaScript", ApplyEdits(source, edits), resultType, analyzer.Parameters));
        }

        // Statements: an immediately invoked function that returns the last expression, Elsa 3's completion value.
        edits.Add(new SourceEdit(last.Start, last.Start, "return "));
        var wrapped = $"(function () {{\n{prelude}{ApplyEdits(source, edits)}\n}})()";
        return Elsa3ExpressionRewriteResult.SuccessReading(analyzer.HasComputedVariableRead, CreateDefinition("JavaScript", wrapped, resultType, analyzer.Parameters));
    }

    /// <summary>
    /// Parses a converted source the way Elsa 4 will evaluate it: strict mode, as one expression in Expression mode and
    /// inside the RunJavaScript arrow wrapper in Script mode (spec 262 R-3). Elsa 3 ran sloppy mode, so what fails here
    /// cannot run in Elsa 4 and is refused. An Expression-mode source that is no longer an expression is refused too,
    /// because Elsa 4 would then run it as statements.
    /// </summary>
    private static Elsa3ExpressionRewriteResult CheckStrictMode(Elsa3ExpressionRewriteResult result, Elsa3JavaScriptMode mode)
    {
        if (!result.Succeeded)
            return result;

        var source = result.Definition!.Source;
        try
        {
            if (mode == Elsa3JavaScriptMode.Expression)
                new Parser().ParseExpression(source, strict: true);
            else
                new Parser(new ParserOptions { AllowReturnOutsideFunction = true }).ParseScript($"(() => {{ {source} }})()", strict: true);
            return result;
        }
        catch (ParseErrorException)
        {
            // The parse error's position is one in the converted, wrapped source, not the Elsa 3 one, so it is not named.
            return Elsa3ExpressionRewriteResult.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.UnsupportedShape,
                "JavaScript uses syntax that only JavaScript's lenient mode (sloppy mode) accepts. Elsa 3 ran scripts in sloppy mode; Elsa 4 runs them in strict mode, where it does not parse.",
                SloppyModeGuidance));
        }
    }

    private const string SloppyModeGuidance =
        "In Elsa 3, remove the syntax that strict mode rejects, and run the migration again. Look for these: a with statement; " +
        "a number written with a leading zero such as 010 (write 8 or 0o10); a function with two parameters of the same name; " +
        "'delete' applied to a variable; a reserved word such as let, static or yield used as a name.";

    private static readonly Elsa3ExpressionRewriteIssue LiquidFileMember = new(
        Elsa3ImportDiagnosticCodes.LiquidFileMember,
        "The Liquid template reads a member of an uploaded file, such as its file name. Elsa 3's Liquid knew no members of a file, so the read gave nothing: an empty text, or false in a condition. Elsa 4 gives the member's value.",
        "No action is needed when the template was meant to use the file's value: it now does. To keep what Elsa 3 rendered, remove the read from the template in Elsa 3 and run the migration again.");

    private static bool IsLiquidIdentifier(string value) =>
        value.Length > 0 && (char.IsLetter(value[0]) || value[0] == '_') &&
        value.Skip(1).All(character => char.IsLetterOrDigit(character) || character is '_' or '-');

    private static Elsa3ExpressionRewriteResult RewriteLiquid(
        string source,
        TypeReference resultType,
        Func<Elsa3AmbientReference, Elsa3ExpressionParameterResolution> resolve)
    {
        var parser = new FluidParser();
        if (!parser.TryParse(source, out var template, out var error) || template is null)
        {
            return Elsa3ExpressionRewriteResult.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.UnsupportedShape,
                LiquidParseMessage(error),
                "Elsa 3 parsed a template only when its activity ran, so a template with a syntax error could sit in a workflow unnoticed; Elsa 4 parses every template before the workflow can be published. " +
                "In Elsa 3, correct the Liquid template at the position this finding gives (line:column inside the template), then run the migration again. " +
                "Before: 'Dear {{ acmeCustomer.name }} {% if %}valued{% endif %}' (an if without a condition). After: 'Dear {{ acmeCustomer.name }} {% if acmeCustomer.isMember %}valued{% endif %}'. " +
                "Check that the corrected template gives the text the workflow needs: a template that never parsed never rendered in Elsa 3."));
        }

        var parameters = new Dictionary<string, ExpressionParameterBinding>(StringComparer.Ordinal);
        var issues = new List<Elsa3ExpressionRewriteIssue>();
        var requestedEdits = new List<LiquidRootEdit>();
        var readsFileMember = false;

        var syntax = EnumerateFluidSyntax(template).ToArray();
        if (syntax.Any(node => node.GetType().Name.Contains("Assign", StringComparison.OrdinalIgnoreCase) ||
                               node.GetType().Name.Contains("Capture", StringComparison.OrdinalIgnoreCase) ||
                               node.GetType().Name.Contains("Increment", StringComparison.OrdinalIgnoreCase) ||
                               node.GetType().Name.Contains("Decrement", StringComparison.OrdinalIgnoreCase)))
        {
            return Elsa3ExpressionRewriteResult.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                "The Liquid template sets a value of its own with an assign, capture, increment or decrement tag. An Elsa 4 template only reads values.",
                "In Elsa 3, remove the tag and read the value where it is needed, or compute it before the template runs: in a Set Variable or Run JavaScript activity placed before this one, whose variable the template then reads. Then run the migration again. " +
                "Before: '{% assign acmeName = Variables.AcmeCustomer.name %}Dear {{ acmeName }}'. After: 'Dear {{ Variables.AcmeCustomer.name }}'."));
        }

        // A loop variable named `variables` would capture the converted `variables.X` reads inside it (spec 1222 FR-028).
        if (syntax.OfType<Fluid.Ast.ForStatement>().Any(loop => loop.Identifier == "variables"))
        {
            return Elsa3ExpressionRewriteResult.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.AmbiguousReference,
                "The Liquid template has a for loop whose loop variable is named 'variables'. The converted template reads the workflow's variables through the name 'variables', so inside that loop those reads would get the loop's item instead.",
                "In Elsa 3, give the loop variable another name, and run the migration again. " +
                "Before: '{% for variables in Variables.AcmeLines %}{{ variables.total }}{% endfor %}'. After: '{% for line in Variables.AcmeLines %}{{ line.total }}{% endfor %}'."));
        }

        foreach (var member in syntax.OfType<Fluid.Ast.MemberExpression>())
        {
            var segments = member.Segments;
            if (segments.Count == 0 || segments[0] is not Fluid.Ast.IdentifierSegment root)
                continue;

            var kind = root.Identifier switch
            {
                "Variables" => Elsa3AmbientReferenceKind.Variable,
                "Input" or "Inputs" => Elsa3AmbientReferenceKind.WorkflowRequest,
                "Output" or "Outputs" => Elsa3AmbientReferenceKind.ActivityResult,
                _ => (Elsa3AmbientReferenceKind?)null,
            };
            if (kind is null)
                continue;

            if (segments.Count < 2 || segments[1] is not Fluid.Ast.IdentifierSegment memberSegment)
            {
                issues.Add(DynamicIssue($"The Liquid template uses '{root.Identifier}' without a fixed name after it (as in '{root.Identifier}.AcmeOrder'), so the converter cannot tell which value is read."));
                continue;
            }

            var resolution = resolve(new Elsa3AmbientReference(kind.Value, memberSegment.Identifier));
            if (!resolution.Succeeded)
            {
                issues.Add(resolution.Issue!);
                continue;
            }

            // Spec 1222 FR-005, FR-026: a variable read keeps a variables root, spelled as the variable is declared.
            if (resolution.VariableName is { } variableName && resolution.Binding is VariableExpressionParameterBinding variable)
            {
                // Spec 1245 FR-010: of a wrapped Execute Workflow result only .Output and .Output.X convert in Liquid; the
                // variable holds the dispatch's Output, so .Output is dropped from the read.
                var wrapped = resolution.WrappedResult is not null;
                if (wrapped && (segments.Count < 3 || segments[2] is not Fluid.Ast.IdentifierSegment { Identifier: "Output" }))
                {
                    issues.Add(Elsa3WrappedResultReads.LiquidRead(variableName));
                    continue;
                }

                if (resolution.ScriptValueKind == Elsa3ScriptValueKind.File && segments.Count > 2)
                    readsFileMember = true;

                var pinned = new VariableExpressionParameterBinding(variable.DeclaringScopeNodeId, variable.VariableKey, ExpressionParameterSurfaces.Variables);
                if (!TryAddParameter(parameters, ExpressionParameterSurfaces.VariablesKey(variableName), pinned, out var variableCollision))
                {
                    issues.Add(variableCollision!);
                    continue;
                }

                requestedEdits.Add(new LiquidRootEdit(root.Identifier, memberSegment.Identifier,
                    IsLiquidIdentifier(variableName) ? $"variables.{variableName}" : $"variables[{JsonSerializer.Serialize(variableName)}]")
                {
                    Trailing = wrapped ? ".Output" : null
                });
                continue;
            }

            // A lowered input or output becomes a bare root; one named `variables` would be the variables root instead.
            if (memberSegment.Identifier == "variables")
            {
                issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.AmbiguousReference,
                    $"The Liquid template reads '{root.Identifier}.variables': an input or output that is named 'variables'. The converted template uses the name 'variables' for the workflow's variables, so this read would get those instead of the value it means.",
                    "In Elsa 3, give the input or output named 'variables' another name (for example 'acmeVariables'), read that name in the template, and run the migration again."));
                continue;
            }

            if (!TryAddParameter(parameters, memberSegment.Identifier, resolution.Binding!, out var collision))
            {
                issues.Add(collision!);
                continue;
            }

            requestedEdits.Add(new LiquidRootEdit(root.Identifier, memberSegment.Identifier));
        }

        if (issues.Count > 0)
            return Elsa3ExpressionRewriteResult.Failure(issues);

        var scan = LiquidTokenScanner.Scan(source);
        var edits = new List<SourceEdit>();
        var used = new HashSet<int>();
        foreach (var requested in requestedEdits)
        {
            var match = scan.FirstOrDefault(candidate =>
                !used.Contains(candidate.Start) &&
                candidate.Root.Equals(requested.Root, StringComparison.Ordinal) &&
                candidate.Member.Equals(requested.Member, StringComparison.Ordinal));
            if (match is null)
            {
                issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.UnsupportedShape,
                    $"The converter could not find the place in the Liquid template where it reads '{requested.Root}.{requested.Member}', so it cannot rewrite that read for Elsa 4.",
                    "In Elsa 3, write the read in its plainest form, for example '{{ Variables.AcmeOrder.total }}', or compute the value in a JavaScript expression instead of in Liquid, and run the migration again. " +
                    "When the template already reads the value that way, the converter does not handle this template: report a converter gap with this definition."));
                continue;
            }

            var end = match.MemberStart + requested.Member.Length;
            if (requested.Trailing is { } trailing)
            {
                if (string.CompareOrdinal(source, end, trailing, 0, trailing.Length) != 0 ||
                    end + trailing.Length < source.Length && (char.IsLetterOrDigit(source[end + trailing.Length]) || source[end + trailing.Length] is '_' or '-'))
                {
                    issues.Add(new Elsa3ExpressionRewriteIssue(
                        Elsa3ImportDiagnosticCodes.UnsupportedShape,
                        $"The converter could not find the place in the Liquid template where it reads '{requested.Root}.{requested.Member}{trailing}', so it cannot rewrite that read for Elsa 4.",
                        "In Elsa 3, write the read in its plainest form, for example '{{ Variables.AcmeOrder.total }}', or compute the value in a JavaScript expression instead of in Liquid, and run the migration again. " +
                        "When the template already reads the value that way, the converter does not handle this template: report a converter gap with this definition."));
                    continue;
                }
                end += trailing.Length;
            }

            used.Add(match.Start);
            edits.Add(requested.Replacement is { } replacement
                ? new SourceEdit(match.Start, end, replacement)
                : new SourceEdit(match.Start, match.MemberStart, string.Empty));
        }

        if (issues.Count > 0)
            return Elsa3ExpressionRewriteResult.Failure(issues);

        return Elsa3ExpressionRewriteResult.Success(CreateDefinition("Liquid", ApplyEdits(source, edits), resultType, parameters))
            .WithConversionNotes(readsFileMember ? [LiquidFileMember] : [], appliedDateInterpretation: false, mayAccessNativeCompletion: false);
    }

    private const string PendingOutcomes = "__elsa3Outcomes";

    private sealed record ScriptOutcomePlan(
        string? Prelude,
        string? SelectionExpression,
        Elsa3ScriptOutcomeConversion? Conversion,
        Elsa3ExpressionRewriteIssue? Issue);

    /// <summary>
    /// Plans the conversion of Elsa 3 <c>setOutcome</c> / <c>setOutcomes</c> (spec 1208 FR-027, Q7). Each call replaces a
    /// pending selection held in a converter-owned local, as Elsa 3's did; every value the script returns becomes
    /// <c>complete(value, pending)</c>, so a script that sets nothing still completes with <c>Done</c>. Literal names
    /// join the node's outcome set. A computed name is faithful only with a known set: a name outside it selects a
    /// converter-declared catch-all with no connection, so that path ends as it did in Elsa 3. With no known set the
    /// conversion is refused; a warning would not make it faithful.
    /// </summary>
    private static ScriptOutcomePlan PlanScriptOutcomes(JavaScriptAnalyzer analyzer, Elsa3ScriptOutcomeContext context)
    {
        var literals = analyzer.OutcomeLiterals.Distinct(StringComparer.Ordinal).ToArray();
        var known = (context.PossibleOutcomes ?? []).Concat(literals).Distinct(StringComparer.Ordinal).ToArray();
        string? catchAll = null;
        if (analyzer.HasComputedOutcome)
        {
            if (context.PossibleOutcomes is not { Count: > 0 })
            {
                return new(null, null, null, new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                    "JavaScript calls 'setOutcome' or 'setOutcomes' with a computed name, and the activity lists no possible outcomes, so Elsa 4 cannot know which outcomes the script selects.",
                    "In Elsa 3, open the activity and list every outcome name the script can set in its Possible Outcomes, and run the migration again. " +
                    "Before: 'setOutcome(getAcmePaid() ? \"Paid\" : \"Open\")' on an activity without possible outcomes. After: the same script, on an activity whose Possible Outcomes are 'Paid' and 'Open'."));
            }

            catchAll = Elsa3ScriptOutcomeConversion.CatchAllOutcome;
            while (known.Contains(catchAll, StringComparer.Ordinal))
                catchAll += " (Elsa 3)";
        }

        var prelude =
            $"let {PendingOutcomes};\n" +
            $"function __elsa3SetOutcome(outcome) {{ {PendingOutcomes} = [outcome]; }}\n" +
            $"function __elsa3SetOutcomes(outcomes) {{ {PendingOutcomes} = Array.from(outcomes); }}\n";
        var selection = PendingOutcomes;
        if (catchAll is not null)
        {
            prelude += "function __elsa3RouteOutcomes(outcomes) { if (outcomes === undefined) return undefined; " +
                       $"const known = {JsonSerializer.Serialize(known)}; " +
                       $"return outcomes.map(outcome => known.includes(outcome) ? outcome : {JsonSerializer.Serialize(catchAll)}); }}\n";
            selection = $"__elsa3RouteOutcomes({PendingOutcomes})";
        }

        return new(prelude, selection, new Elsa3ScriptOutcomeConversion(literals, catchAll)
        {
            HasInvalidLiteralSelection = analyzer.HasInvalidLiteralOutcomeSelection,
            HasComputedSelectionSet = analyzer.HasComputedOutcomeSet
        }, null);
    }

    /// <summary>
    /// Wraps <c>source[start..end]</c> as the result of <c>complete((result), selection)</c>. Parenthesized, so a comma
    /// expression (<c>return a, b;</c>) stays one argument whose value is its last operand, as Elsa 3 returned it.
    /// </summary>
    private static void AddCompletion(List<SourceEdit> edits, int start, int end, string selection)
    {
        edits.Add(new SourceEdit(start, start, "complete(("));
        edits.Add(new SourceEdit(end, end, $"), {selection})"));
    }

    /// <summary>A script that ends without returning still completes with its pending selection.</summary>
    private static string FinalCompletion(string? selection) =>
        selection is null ? string.Empty : $"\nreturn complete(undefined, {selection});";

    /// <summary>
    /// Whether a statement never completes normally: every path through it returns or throws. Loops, switches and
    /// labelled statements are not followed; they count as able to complete.
    /// </summary>
    private static bool AlwaysReturns(Node? statement) => statement switch
    {
        ReturnStatement or ThrowStatement => true,
        BlockStatement block => block.Body.Any(AlwaysReturns),
        IfStatement { Alternate: { } alternate } branch => AlwaysReturns(branch.Consequent) && AlwaysReturns(alternate),
        TryStatement attempt => AlwaysReturns(attempt.Finalizer) ||
                                (AlwaysReturns(attempt.Block) && (attempt.Handler is null || AlwaysReturns(attempt.Handler.Body))),
        _ => false,
    };

    /// <summary>The <c>return</c> statements outside every function, which Elsa 3 allowed and evaluated as the result.</summary>
    private static void CollectTopLevelReturns(Node node, List<ReturnStatement> returns)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child is IFunction)
                continue;
            if (child is ReturnStatement statement)
                returns.Add(statement);
            CollectTopLevelReturns(child, returns);
        }
    }

    /// <summary>
    /// Where an expression statement's expression ends in the source: before its semicolon, if it has one. The parser's
    /// expression range leaves out enclosing parentheses, so <c>({ a: 1 })</c> must be cut by the statement, not by it.
    /// </summary>
    private static int ExpressionEnd(string source, ExpressionStatement statement) =>
        statement.End > statement.Expression.End && source[statement.End - 1] == ';' ? statement.End - 1 : statement.End;

    /// <summary>
    /// Ends a RunJavaScript body with a newline when its last line holds a <c>//</c>. Elsa 4 wraps the body on one line, so
    /// a trailing line comment would swallow the end of the wrapper; Elsa 3 ran the body as is (spec 262 R-5). A
    /// <c>//</c> inside a string on that line also gets the newline, which is harmless.
    /// </summary>
    private static string EndScript(string script) =>
        script.AsSpan(script.LastIndexOf('\n') + 1).Contains("//", StringComparison.Ordinal) ? script + "\n" : script;

    private static ExpressionDefinition CreateDefinition(
        string language,
        string source,
        TypeReference resultType,
        IReadOnlyDictionary<string, ExpressionParameterBinding> parameters) =>
        new(
            language,
            source,
            resultType,
            parameters,
            JsonSerializer.SerializeToElement(new { }),
            ExpressionCapabilityProfiles.BindingReadonlyV1);

    private static bool TryAddParameter(
        IDictionary<string, ExpressionParameterBinding> parameters,
        string name,
        ExpressionParameterBinding binding,
        out Elsa3ExpressionRewriteIssue? issue)
    {
        if (!parameters.TryGetValue(name, out var existing))
        {
            parameters.Add(name, binding);
            issue = null;
            return true;
        }

        if (Equals(existing, binding))
        {
            issue = null;
            return true;
        }

        issue = new Elsa3ExpressionRewriteIssue(
            Elsa3ImportDiagnosticCodes.AmbiguousReference,
            $"The expression reads two different values that would both be called '{name}' in the converted expression, for example a variable and an input, or a variable and an activity's output, of the same name.",
            "In Elsa 3, rename one of the two (the variable, the input or the output) so that their names differ, use the new name in the expression, and run the migration again.");
        return false;
    }

    private static Elsa3ExpressionRewriteIssue DynamicIssue(string message) => new(
        Elsa3ImportDiagnosticCodes.DynamicAccessor,
        message,
        "The converter has to see in the text of the expression which variable, input or activity output is read. In Elsa 3, name it directly and run the migration again. " +
        "Read an input with its name as fixed text: 'getInput(\"AcmeOrderId\")', not 'getInput(name)'. " +
        "Call a function where it is used: 'getAcmeTotal()', not 'const read = getAcmeTotal; read()'. " +
        "Read an activity's output from a variable the activity stores it in (select a variable for that output on the activity), not through getOutputFrom. " +
        "In a Liquid template, write the name after the root: '{{ Variables.AcmeOrder }}', not '{{ Variables[name] }}'.");

    // Fluid's message and position, without the "Source:" part that follows them: that part quotes the template, and a
    // report carries no input text.
    private static string LiquidParseMessage(string? error)
    {
        var reason = error ?? string.Empty;
        var quoted = reason.IndexOf("Source:", StringComparison.Ordinal);
        reason = (quoted < 0 ? reason : reason[..quoted]).Trim().TrimEnd('.');
        return reason.Length == 0 ? "Liquid could not be parsed." : $"Liquid could not be parsed: {reason}.";
    }

    // The script's last statement decides its result, and that statement gives none Elsa 4 can return.
    private static Elsa3ExpressionRewriteIssue CompletionValueIssue(string message) => new(
        Elsa3ImportDiagnosticCodes.DynamicAccessor,
        message,
        "Elsa 3 took the value of the last statement that ran as the script's result when no return ran. Elsa 4 runs the script as a function body, whose only result is what it returns. " +
        "In Elsa 3, make every path through the script end in a return, then run the migration again. " +
        "Before: 'if (acmeOrder.paid) { return 'Paid' }'. After: 'if (acmeOrder.paid) { return 'Paid' } return null;'. " +
        "Before: 'if (acmeOrder.paid) { 'Paid' } else { 'Open' }'. After: 'if (acmeOrder.paid) { return 'Paid' } else { return 'Open' }'. " +
        "Check, for each path that had no return, what the script gave in Elsa 3 and return exactly that: the value of the last expression statement that ran, or nothing (return null) when the last statement that ran was an if or a loop that gave no value (an if whose condition was false, for example), even after an earlier expression statement. A declaration at the end does not change the result: the value of the statement before it stays.");

    private static string ApplyEdits(string source, IEnumerable<SourceEdit> edits)
    {
        var result = source;
        // Replace the original token before inserting a wrapper at the same source offset.
        foreach (var edit in edits.OrderByDescending(x => x.Start).ThenByDescending(x => x.End))
            result = string.Concat(result.AsSpan(0, edit.Start), edit.Replacement, result.AsSpan(edit.End));
        return result;
    }

    private static IEnumerable<object> EnumerateFluidSyntax(object root)
    {
        var pending = new Stack<object>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        pending.Push(root);

        while (pending.TryPop(out var current))
        {
            if (!seen.Add(current))
                continue;
            yield return current;

            foreach (var property in current.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (property.GetIndexParameters().Length != 0 || property.GetMethod is null)
                    continue;
                var value = property.GetValue(current);
                if (value is null || value is string)
                    continue;

                if (value is IEnumerable values)
                {
                    foreach (var item in values)
                    {
                        if (item is not null && IsFluidSyntax(item.GetType()))
                            pending.Push(item);
                    }
                }
                else if (IsFluidSyntax(value.GetType()))
                    pending.Push(value);
            }
        }
    }

    private static bool IsFluidSyntax(Type type) =>
        type.Namespace?.StartsWith("Fluid.Ast", StringComparison.Ordinal) == true ||
        type.FullName?.Equals("Fluid.Parser.FluidTemplate", StringComparison.Ordinal) == true;

    private sealed class JavaScriptAnalyzer(
        Func<Elsa3AmbientReference, Elsa3ExpressionParameterResolution> resolve)
    {
        /// <summary>Script mode with a known node: <c>setOutcome</c> / <c>setOutcomes</c> are converted, not refused.</summary>
        public bool AllowsOutcomeSetters { get; init; }

        /// <summary>
        /// Each member name of a prefixed host function, with the functions that carry it: the Elsa 3 globals they replace.
        /// A name in <c>NeverMatchedGlobals</c> (<c>getVariable</c>, the setters, <c>getCorrelationId</c>, JavaScript and CLR
        /// globals, …) keeps its own conversion or refusal. Of the Elsa 3 functions the converter refuses, the byte and stream helpers, <c>getConfig</c>, the
        /// definition readers and <c>getLastResult</c> can be replaced.
        /// </summary>
        public IReadOnlyDictionary<string, string[]> ReplacedGlobals { get; init; } = new Dictionary<string, string[]>(StringComparer.Ordinal);

        /// <summary>
        /// Both modes read variables through the Elsa 4 <c>variables</c> root (spec 1222 FR-026, FR-027): an input
        /// expression from its input snapshot, a RunJavaScript body over its variable session (FR-026a, FR-033). A
        /// computed read keeps its form and is served by the run-time lookup.
        /// </summary>
        public Elsa3JavaScriptMode Mode { get; init; }

        /// <summary>
        /// Whether a Run JavaScript body runs in a reusable workflow's body (spec 1241): it writes the body's own variables,
        /// but not the reusable workflow's inputs or running-workflow state.
        /// </summary>
        public bool IsReusable { get; init; }

        /// <summary>
        /// Spec 1231 FR-032, spec 1241: a Run JavaScript body, in a workflow or in a reusable workflow's body, converts
        /// Elsa 3's variable setters and member changes to writes through <c>variables</c>. Input expressions never write.
        /// </summary>
        private bool ConvertsVariableWrites => Mode == Elsa3JavaScriptMode.Script;

        /// <summary>A closed reusable body's script does not change running-workflow state; its Correlate, Set Name and Set Output nodes do (spec 1244).</summary>
        private bool ConvertsWorkflowState => Mode == Elsa3JavaScriptMode.Script && !IsReusable;

        /// <summary>The script's last top-level statement, which becomes its <c>return</c>: a converted setter there keeps returning nothing.</summary>
        public Node? TrailingStatement { get; init; }

        // Setter calls that stand alone as a statement (not the trailing one), whose value nothing reads.
        private readonly HashSet<CallExpression> _statementCalls = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Why the member-change target <see cref="IsVariableMemberTarget"/> just checked is ambiguous in a reusable workflow
        /// (spec 1241): its variable shares its name with an input, or its generated getter's name is ambiguous. Reset before
        /// each check.
        /// </summary>
        private Elsa3ExpressionRewriteIssue? _ambiguousMemberTarget;

        /// <summary>The script's GUIDs, which were live .NET objects in Elsa 3 (#6411).</summary>
        public required Elsa3GuidFlow Guids { get; init; }

        /// <summary>The source being converted, for quoting the offending expression in a diagnostic.</summary>
        public string Source { get; init; } = string.Empty;

        /// <summary>How Elsa 3 local date and time is read (spec 1223 FR-034).</summary>
        public Elsa3DateInterpretation DateInterpretation { get; init; }

        /// <summary>The Elsa 3 server's IANA zone under <see cref="Elsa3DateInterpretation.SourceTimeZone"/>.</summary>
        public string? SourceTimeZone { get; init; }

        /// <summary>Behaviour warnings of a successful conversion: a rewritten <c>toJson</c>, a date assumed UTC.</summary>
        public List<Elsa3ExpressionRewriteIssue> Warnings { get; } = [];

        /// <summary>Whether the date interpretation decided how an expression converted.</summary>
        public bool AppliedDateInterpretation { get; private set; }

        /// <summary>
        /// The Elsa 4 read paths (<c>variables.x</c>, <c>args.x</c>) of values that were live .NET objects in Elsa 3, for
        /// the .NET-usage analysis (FR-016).
        /// </summary>
        public Dictionary<string, JavaScriptDotNetValueKind> KnownDotNetValues { get; } = new(StringComparer.Ordinal);

        private bool _usesZonedHelper;

        /// <summary>Reads rewritten from a date-typed Elsa 3 value to a <c>Date</c> (FR-032): known dates.</summary>
        private readonly HashSet<Node> _dateReads = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// The names each scope declares as an alias of a known date (FR-022), keyed by that scope: an inner declaration
        /// of the same name is another variable. Only a name the script never assigns again is an alias; a reassigned
        /// name is not classified (a value reached indirectly, the recorded gap), so no guess about which assignment ran
        /// is needed.
        /// </summary>
        private readonly Dictionary<HashSet<string>, HashSet<string>> _dateAliases = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Per declaring scope, the names the script assigns again after declaring them: an assignment, an update, a
        /// second initialized declaration of the same var (var d = new Date(); ... var d = 'x'), or a var loop head.
        /// Keyed by the same scope sets the visit uses, so a name in another function or block is another variable.
        /// </summary>
        private readonly Dictionary<HashSet<string>, HashSet<string>> _reassigned = new(ReferenceEqualityComparer.Instance);

        /// <summary>Each scope node's declared names, computed once, so the pre-scan and the visit share the same sets.</summary>
        private readonly Dictionary<Node, HashSet<string>?> _scopeCache = new(ReferenceEqualityComparer.Instance);

        private HashSet<string>? CachedScope(Node node)
        {
            if (!_scopeCache.TryGetValue(node, out var scope))
            {
                scope = ScopeOf(node);
                if (node is IFunction { Body: BlockStatement body })
                {
                    // Parameter initializers precede the body environment. Body var declarations
                    // must not hide an outer helper until traversal enters that body.
                    var bodyScope = ScopeOf(body)!;
                    CollectVarDeclarations(body, bodyScope);
                    _scopeCache[body] = bodyScope;
                }
                if (node is SwitchStatement selection)
                {
                    // All cases share one lexical environment, entered after the discriminant.
                    // Associate the same set with each case so the pre-scan and visit agree.
                    foreach (var @case in selection.Cases)
                        _scopeCache[@case] = scope;
                    scope = null;
                }
                _scopeCache[node] = scope;
            }
            return scope;
        }

        /// <summary>
        /// Collects the function declarations inside a block (Annex B): any not directly in the script body or a function
        /// body, each with the script or function body that encloses it. A use outside the block but inside that body is
        /// refused as such, not as a custom global; a use elsewhere names a global, as it did in Elsa 3. A block function
        /// whose name the enclosing body also declares with <c>var</c> is refused at once: Elsa 3 assigned the function to
        /// that variable when the block ran, Elsa 4 does not.
        /// </summary>
        public void CollectBlockFunctions(Script root) => Collect(root, root, topLevel: true);

        /// <summary>The syntax path of <see cref="Collect"/>, from the script down to the node whose children it visits.</summary>
        private readonly List<Node> _collectPath = [];

        private void Collect(Node node, Node body, bool topLevel)
        {
            _collectPath.Add(node);
            try
            {
                CollectChildren(node, body, topLevel);
            }
            finally
            {
                _collectPath.RemoveAt(_collectPath.Count - 1);
            }
        }

        private void CollectChildren(Node node, Node body, bool topLevel)
        {
            foreach (var child in node.ChildNodes)
            {
                if (child is FunctionDeclaration { Id: { } id } && !topLevel)
                {
                    if (!_blockFunctions.TryGetValue(id.Name, out var bodies))
                        _blockFunctions[id.Name] = bodies = [];
                    bodies.Add(body);
                    if (VarNames(body).Contains(id.Name) && _reportedBlockFunctions.Add(id.Name))
                        Issues.Add(BlockFunctionOverVar(id.Name));
                    else if (DeclaredOutsideBlock(id.Name, body) && UsedOutsideBlock(id.Name, body) && _reportedBlockFunctions.Add(id.Name))
                        Issues.Add(BlockFunctionOverOuterDeclaration(id.Name));
                }
                if (child is IFunction function)
                {
                    _collectPath.Add(child);
                    try
                    {
                        foreach (var part in child.ChildNodes)
                        {
                            if (ReferenceEquals(part, function.Body) && part is BlockStatement)
                                Collect(part, part, topLevel: true);
                            else
                                Collect(part, body, topLevel: false);
                        }
                    }
                    finally
                    {
                        _collectPath.RemoveAt(_collectPath.Count - 1);
                    }
                    continue;
                }

                if (child is StaticBlock)
                {
                    Collect(child, child, topLevel: true);
                    continue;
                }

                Collect(child, body, topLevel: false);
            }
        }

        /// <summary>
        /// Whether a scope that encloses the block of the block function <paramref name="name"/> (the node whose children
        /// <see cref="Collect"/> visits, with its switch statement for a case) declares that name too, with var, let, const,
        /// function or class, in this function or an outer one, while Elsa 3's Annex B still hoisted the function: a parameter
        /// of that name of the function whose body is <paramref name="body"/>, or a let, const or class of that name (or a
        /// function in a block) between the block and that body, stopped the hoisting in Elsa 3 too, so then nothing differs
        /// (FR-026: only changed behaviour is refused).
        /// </summary>
        private bool DeclaredOutsideBlock(string name, Node body)
        {
            var block = _collectPath.Count - 1;
            if (_collectPath[block] is SwitchCase)
                block--;
            var enclosing = _collectPath.Take(block).OfType<IFunction>().LastOrDefault(function => ReferenceEquals(function.Body, body));
            if (enclosing is not null)
            {
                var parameters = new HashSet<string>(StringComparer.Ordinal);
                foreach (var parameter in enclosing.Params)
                    CollectBindings(parameter, parameters);
                if (parameters.Contains(name))
                    return false;
            }

            // Annex B hoisted the function only where a var of its name would not clash with a lexical declaration in a
            // scope from the block's parent up to its var scope (the body).
            var bodyIndex = _collectPath.FindLastIndex(block, node => ReferenceEquals(node, body));
            for (var index = Math.Max(bodyIndex, 0); index < block; index++)
            {
                if (LexicalNames(_collectPath[index], varScope: index == bodyIndex).Contains(name))
                    return false;
            }

            for (var index = 0; index < block; index++)
            {
                var scope = _collectPath[index];
                if (ReferenceEquals(scope, enclosing))
                {
                    if (enclosing.Id is { Name: var functionName } && functionName == name)
                        return true;
                    continue;
                }

                if (ScopeOf(scope)?.Contains(name) == true)
                    return true;
                if (index > 0 && _collectPath[index - 1] is IFunction { Body: var functionBody } && ReferenceEquals(functionBody, scope) &&
                    VarNames(scope).Contains(name))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// The names a scope declares lexically, which a var of the same name in its var scope would clash with: in a var
        /// scope (a script or function body) its top-level let, const and class declarations, whose function declarations
        /// are var-like; in a block, switch or loop head every declaration it scopes. A catch parameter does not clash (Annex B).
        /// </summary>
        private static HashSet<string> LexicalNames(Node scope, bool varScope)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (varScope)
            {
                var statements = scope switch
                {
                    Script script => script.Body.Cast<Node>(),
                    BlockStatement block => block.Body.Cast<Node>(),
                    _ => [],
                };
                foreach (var statement in statements)
                {
                    if (statement is VariableDeclaration { Kind: not VariableDeclarationKind.Var } declaration)
                        CollectLexicalDeclaration(declaration, names);
                    else if (statement is ClassDeclaration { Id: { } classId })
                        CollectBindings(classId, names);
                }
                return names;
            }

            if (scope is not CatchClause && ScopeOf(scope) is { } scoped)
                names.UnionWith(scoped);
            return names;
        }

        /// <summary>
        /// Whether <paramref name="body"/>, the script or function body of the block function <paramref name="name"/>,
        /// refers to that name outside the function's block (with its switch statement for a case), nested functions
        /// included. Elsa 3 (Annex B) resolved such a use to the block's function; Elsa 4 resolves it to the outer declaration.
        /// </summary>
        private bool UsedOutsideBlock(string name, Node body)
        {
            var block = _collectPath[^1] is SwitchCase && _collectPath.Count >= 2 ? _collectPath[^2] : _collectPath[^1];
            return Refers(body, null);

            bool Refers(Node node, Node? parent)
            {
                if (ReferenceEquals(node, block))
                    return false;
                if (node is Identifier identifier && identifier.Name == name && IsReference(identifier, parent))
                    return true;
                foreach (var child in node.ChildNodes)
                {
                    if (Refers(child, node))
                        return true;
                }
                return false;
            }

            static bool IsReference(Identifier identifier, Node? parent) => parent switch
            {
                MemberExpression { Computed: false } member => !ReferenceEquals(member.Property, identifier),
                Property { Computed: false, Shorthand: false } property => !ReferenceEquals(property.Key, identifier),
                VariableDeclarator declarator => !ReferenceEquals(declarator.Id, identifier),
                IFunction function => ReferenceEquals(function.Body, identifier),
                ClassDeclaration declaration => ReferenceEquals(declaration.SuperClass, identifier),
                ClassExpression expression => ReferenceEquals(expression.SuperClass, identifier),
                _ => true,
            };
        }

        /// <summary>The names a script or function body declares with <c>var</c>, computed once per body.</summary>
        private HashSet<string> VarNames(Node body)
        {
            if (!_bodyVarNames.TryGetValue(body, out var names))
            {
                names = new HashSet<string>(StringComparer.Ordinal);
                CollectVarDeclarations(body, names);
                _bodyVarNames[body] = names;
            }
            return names;
        }

        private readonly Dictionary<Node, HashSet<string>> _bodyVarNames = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Whether <paramref name="name"/>, undeclared where it is used, is a block function of a script or function body
        /// that encloses the use (Annex B): Elsa 3 resolved it to that function, Elsa 4 to nothing.
        /// </summary>
        private bool IsBlockFunctionUse(string name) =>
            _blockFunctions.TryGetValue(name, out var bodies) &&
            bodies.Any(body => _syntaxParents.Any(parent => ReferenceEquals(parent, body)));

        public void CollectReassignedNames(Node root)
        {
            var scopes = new List<HashSet<string>>();
            var initialized = new Dictionary<HashSet<string>, HashSet<string>>(ReferenceEqualityComparer.Instance);
            Collect(root);

            void Collect(Node node)
            {
                var scope = CachedScope(node);
                if (scope is not null)
                    scopes.Add(scope);
                foreach (var name in WrittenNames(node))
                    Mark(name);
                switch (node)
                {
                    // A var loop head assigns the function's var on every iteration.
                    case ForInStatement { Left: VariableDeclaration { Kind: VariableDeclarationKind.Var } loopHead }:
                        MarkBindings(loopHead);
                        break;
                    case ForOfStatement { Left: VariableDeclaration { Kind: VariableDeclarationKind.Var } loopHead }:
                        MarkBindings(loopHead);
                        break;
                    // A second initialized declaration of the same variable assigns it again.
                    case VariableDeclarator { Init: not null } declarator:
                        var names = new HashSet<string>(StringComparer.Ordinal);
                        CollectBindings(declarator.Id, names);
                        foreach (var name in names)
                        {
                            if (Resolve(name) is not { } declaring)
                                continue;
                            if (!initialized.TryGetValue(declaring, out var seen))
                                initialized[declaring] = seen = new HashSet<string>(StringComparer.Ordinal);
                            if (!seen.Add(name))
                                Mark(name);
                        }


                        break;
                }

                foreach (var child in node.ChildNodes)
                    Collect(child);
                if (scope is not null)
                    scopes.RemoveAt(scopes.Count - 1);
            }

            HashSet<string>? Resolve(string name)
            {
                for (var index = scopes.Count - 1; index >= 0; index--)
                {
                    if (scopes[index].Contains(name))
                        return scopes[index];
                }

                return null;
            }

            void Mark(string name)
            {
                if (Resolve(name) is not { } declaring)
                    return;
                if (!_reassigned.TryGetValue(declaring, out var names))
                    _reassigned[declaring] = names = new HashSet<string>(StringComparer.Ordinal);
                names.Add(name);
            }

            void MarkBindings(VariableDeclaration declaration)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var declarator in declaration.Declarations)
                    CollectBindings(declarator.Id, names);
                foreach (var name in names)
                    Mark(name);
            }
        }

        /// <summary>The innermost visible scope that declares <paramref name="name"/>, or null for a global.</summary>
        private HashSet<string>? DeclaringScope(string name)
        {
            for (var index = _scopes.Count - 1; index >= 0; index--)
            {
                if (_scopes[index].Contains(name))
                    return _scopes[index];
            }

            return null;
        }

        private bool IsDateAlias(string name) =>
            DeclaringScope(name) is { } scope && _dateAliases.TryGetValue(scope, out var aliases) && aliases.Contains(name);

        /// <summary>Whether the converted source reads variables by a computed name, which publish serves by the run-time fallback.</summary>
        public bool HasComputedVariableRead { get; private set; }

        public bool CallsOutcomeSetter { get; private set; }
        public bool HasComputedOutcome { get; private set; }
        public bool HasComputedOutcomeSet { get; private set; }
        public bool HasInvalidLiteralOutcomeSelection { get; private set; }
        public List<string> OutcomeLiterals { get; } = [];
        public bool DeclaresComplete { get; private set; }
        public bool MayAccessNativeCompletion { get; private set; }

        private void RecordOutcomeSetter(CallExpression call, string name)
        {
            CallsOutcomeSetter = true;
            var argument = call.Arguments.Count == 1 ? call.Arguments[0] : null;
            if (name == "setOutcome" && argument is Literal { Value: string literal })
            {
                OutcomeLiterals.Add(literal);
                return;
            }

            if (name == "setOutcomes" && argument is ArrayExpression array &&
                array.Elements.All(element => element is Literal { Value: string }))
            {
                var names = array.Elements.Select(element => (string)((Literal)element!).Value!).Distinct(StringComparer.Ordinal).ToArray();
                OutcomeLiterals.AddRange(names);
                HasInvalidLiteralOutcomeSelection |= names.Contains("Done", StringComparer.Ordinal) && names.Any(value => value != "Done");
                return;
            }

            HasComputedOutcome = true;
            HasComputedOutcomeSet |= name == "setOutcomes";
        }

        private static readonly HashSet<string> StateSetters = new(StringComparer.Ordinal)
            { "setOutput", "setCorrelationId", "setWorkflowInstanceName" };
        private static readonly HashSet<string> StateGetters = new(StringComparer.Ordinal)
            { "getCorrelationId", "getWorkflowInstanceName" };

        private static readonly HashSet<string> SetterCalls = new(StringComparer.Ordinal)
        {
            "setVariable", "setOutput", "setInput", "setResult",
        };
        /// <summary>
        /// Elsa 3 string helpers with an exact Elsa 4 equivalent, and the local function each call becomes. The
        /// whitespace class is .NET's <c>char.IsWhiteSpace</c> set, which differs from JavaScript's <c>\s</c>
        /// (spec 247 research R-6).
        /// </summary>
        private static readonly Dictionary<string, (string Name, string Declaration)> InlineHelpers = new(StringComparer.Ordinal)
        {
            ["isNullOrEmpty"] = ("__isNullOrEmpty",
                "function __isNullOrEmpty(v) { return v == null || v === \"\"; }"),
            ["isNullOrWhiteSpace"] = ("__isNullOrWhiteSpace",
                "function __isNullOrWhiteSpace(v) { return v == null || /^[\\t-\\r \\u0085\\u00A0\\u1680\\u2000-\\u200A\\u2028\\u2029\\u202F\\u205F\\u3000]*$/.test(v); }"),
        };

        private readonly SortedSet<string> _helpers = new(StringComparer.Ordinal);

        /// <summary>Replaced globals already refused for a non-call reference, so each is reported once (#5691).</summary>
        private readonly HashSet<string> _reportedReplacedReferences = new(StringComparer.Ordinal);

        /// <summary>How a missing global is used, most specific first: the report keeps the guidance of the first kind present.</summary>
        private enum GlobalUse
        {
            /// <summary>A direct call <c>name(…)</c>, the use a registered host function takes over.</summary>
            Call,

            /// <summary>An object: a member root (<c>myLib.format(1)</c>) or a <c>new</c> target.</summary>
            Object,

            /// <summary>Any other read: a callback, an alias, a tagged template.</summary>
            Value,
        }

        /// <summary>One use of a missing global: its refusal, its kind and where in the Elsa 3 source the use starts.</summary>
        private readonly record struct MissingGlobalUse(Elsa3ExpressionRewriteIssue Issue, GlobalUse Use, int Position);

        /// <summary>
        /// The refusals of undeclared custom globals, called or read as values (spec 1237 FR-016a), one per use: each names a
        /// component the user must build. They are collected apart from <see cref="Issues"/> because a write that makes the
        /// name the script's own can come after the use; <see cref="ReportableMissingGlobals"/> filters and deduplicates
        /// them once the visit is done. A refusal for .NET usage stands alone: a .NET type read as a global is not a custom
        /// global.
        /// </summary>
        private readonly List<MissingGlobalUse> _missingGlobals = [];

        /// <summary>
        /// Undeclared names the script writes (sloppy-mode implicit globals it creates itself), each with where its first
        /// write takes effect in the source: the end of the assignment, after its right side, or of a for-in/of loop head.
        /// </summary>
        private readonly Dictionary<string, int> _undeclaredWrites = new(StringComparer.Ordinal);

        /// <summary>Whether the script has a with statement, whose names resolve against an object, not the globals.</summary>
        private bool _usesWith;

        /// <summary>
        /// How many with statement bodies enclose the node being visited: a name used there resolves against the statement's
        /// object first, so it is not known to be a custom global and is not reported.
        /// </summary>
        private int _withBodyDepth;

        /// <summary>
        /// The global names refused on another ground than a missing custom global: the Elsa 3 globals Elsa 4 does not have
        /// (<c>DateTime</c>, <c>Guid</c>, ...), <c>crypto</c>, and the host functions refused as unknown, unapproved or
        /// built-in where no host function can take them over. A .NET usage rooted in one of them is not refused a second time.
        /// </summary>
        public HashSet<string> RefusedGlobalNames { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Function declarations inside a block (not at the top of the script or of a function body), each with the script
        /// or function bodies that enclose one of that name. Elsa 3's sloppy mode also made each a variable of the enclosing
        /// function (Annex B); Elsa 4's strict mode scopes it to its block, so a use outside the block names nothing.
        /// </summary>
        private readonly Dictionary<string, List<Node>> _blockFunctions = new(StringComparer.Ordinal);

        /// <summary>Block-scoped functions already refused for a use outside their block, so each is reported once.</summary>
        private readonly HashSet<string> _reportedBlockFunctions = new(StringComparer.Ordinal);

        /// <summary>Whether a .NET namespace root or importNamespace was already refused.</summary>
        private bool _reportedClrNamespace;

        /// <summary>
        /// The missing globals to report (spec 1237 FR-016a): one per component name, in order of first use, with the
        /// guidance of its most specific use (a direct call's if any use is one, else an object use's, else a value use's).
        /// A name the script writes itself (an implicit global it creates, refused as an undeclared write) is left out when
        /// every use comes after its first write in source order; a use before it, or inside the right side of the
        /// assignment that writes it (<c>foo = foo || {}</c>), read a custom global Elsa 3 provided. A use in a with
        /// statement's body (refused itself) is never recorded: its names resolve against the statement's object first, so
        /// none of them is known to be a custom global. Uses elsewhere in the script are reported as usual.
        /// </summary>
        public IEnumerable<Elsa3ExpressionRewriteIssue> ReportableMissingGlobals => _missingGlobals
            .Select((use, index) => (use, index, name: ComponentNameOf(use.Issue)))
            .GroupBy(entry => entry.name ?? $"\0{entry.index}", StringComparer.Ordinal)
            .Where(group => group.First().name is not { } name ||
                            !_undeclaredWrites.TryGetValue(name, out var firstWrite) ||
                            group.Any(entry => entry.use.Position < firstWrite))
            .Select(group => group.OrderBy(entry => entry.use.Use).ThenBy(entry => entry.index).First().use.Issue);

        private static string? ComponentNameOf(Elsa3ExpressionRewriteIssue issue) =>
            issue.Metadata is not null && issue.Metadata.TryGetValue(Elsa3MigrationDiagnosticMetadataKeys.ComponentName, out var name) ? name : null;

        /// <summary>
        /// Records a missing global's refusal for the use that starts at <paramref name="at"/>, unless the use is in a with
        /// statement's body.
        /// </summary>
        private void AddMissingGlobal(Elsa3ExpressionRewriteIssue issue, Node at, GlobalUse use)
        {
            if (_withBodyDepth == 0)
                _missingGlobals.Add(new MissingGlobalUse(issue, use, at.Start));
        }

        /// <summary>The local functions the rewritten source calls, one per line, or empty.</summary>
        public string Prelude =>
            string.Concat(_helpers.Select(helper => InlineHelpers[helper].Declaration + "\n")) +
            (_usesZonedHelper ? Elsa3ZonedDateHelper.Declaration(SourceTimeZone!) + "\n" : string.Empty);

        /// <summary>Elsa 3 built-ins that read instance metadata, and the parameter each one becomes.</summary>
        private static readonly Dictionary<string, (string Member, string Parameter)> InstanceMembers = new(StringComparer.Ordinal)
        {
            ["getCorrelationId"] = (WorkflowInstanceExpressionParameterBinding.Members.CorrelationId, "workflowCorrelationId"),
            ["getWorkflowInstanceId"] = (WorkflowInstanceExpressionParameterBinding.Members.InstanceId, "workflowInstanceId"),
        };

        private static readonly HashSet<string> PureGlobalCalls = new(StringComparer.Ordinal)
        {
            "Boolean", "Number", "String", "parseFloat", "parseInt",
        };

        /// <summary>
        /// Globals Elsa 3 put into the engine that Elsa 4 does not have: CLR types and the optional lodash and moment
        /// libraries. Reading or constructing them would fail at run time (plan D-14). <c>Date</c> is native JavaScript
        /// and converts (spec 1223 FR-014).
        /// </summary>
        internal static readonly HashSet<string> ElsaThreeGlobals = new(StringComparer.Ordinal)
        {
            "DateTime", "DateTimeOffset", "TimeSpan", "Guid", "Random", "_", "moment",
        };

        /// <summary>
        /// The CLR namespace roots and the namespace import Elsa 3 put into the engine when CLR access was on. A use is
        /// .NET usage (VF-IMP-012), never a custom global.
        /// </summary>
        private static readonly HashSet<string> ClrNamespaceRoots = new(StringComparer.Ordinal)
        {
            "System", "Microsoft", "importNamespace",
        };

        private static Elsa3ExpressionRewriteIssue ClrNamespaceUsage() => new(
            Elsa3ImportDiagnosticCodes.DotNetMemberUsage,
            "JavaScript uses a .NET namespace (System or Microsoft) or importNamespace, which Elsa 3 provided when CLR access was on. " +
            "Elsa 4 values are JSON and expressions have no .NET types.",
            "Rewrite the expression in the Elsa 3 workflow with JavaScript or an Elsa 4 built-in function, or move the .NET call into an activity, before import.");

        private static Elsa3ExpressionRewriteIssue BlockFunctionUse(string name) => new(
            Elsa3ImportDiagnosticCodes.UnsupportedShape,
            $"JavaScript uses '{name}' outside the block that declares it as a function. Elsa 3's sloppy mode made the function visible " +
            "outside its block; Elsa 4 runs in strict mode, where it is not.",
            $"Declare '{name}' at the top of the script or of the enclosing function, outside any block, in the Elsa 3 workflow before import.");

        private static Elsa3ExpressionRewriteIssue BlockFunctionOverVar(string name) => new(
            Elsa3ImportDiagnosticCodes.UnsupportedShape,
            $"JavaScript declares '{name}' as a function inside a block and with var in the enclosing function or script. Elsa 3's sloppy mode " +
            "assigned the function to that variable when the block ran; Elsa 4 runs in strict mode, where the variable keeps its own value.",
            $"Declare '{name}' at the top of the script or of the enclosing function, outside any block, in the Elsa 3 workflow before import.");

        private static Elsa3ExpressionRewriteIssue BlockFunctionOverOuterDeclaration(string name) => new(
            Elsa3ImportDiagnosticCodes.UnsupportedShape,
            $"JavaScript declares '{name}' as a function inside a block, declares '{name}' again in an enclosing scope and uses it outside that block. " +
            "Elsa 3's sloppy mode made the block's function visible in the whole enclosing function or script; Elsa 4 runs in strict mode, " +
            "where a use outside the block reads the outer declaration.",
            $"Declare '{name}' at the top of the script or of the enclosing function, outside any block, in the Elsa 3 workflow before import.");

        private static readonly Elsa3ExpressionRewriteIssue WithStatementUse = new(
            Elsa3ImportDiagnosticCodes.UnsupportedShape,
            "JavaScript uses a with statement, which only works in Elsa 3's sloppy mode; Elsa 4 runs it in strict mode, where it does not parse.",
            SloppyModeGuidance);

        /// <summary>
        /// Standard JavaScript globals: Elsa 3 ran them natively, so a host function that happens to carry one as its member
        /// name did not replace them.
        /// </summary>
        private static readonly HashSet<string> NativeJavaScriptGlobals = new(StringComparer.Ordinal)
        {
            "globalThis", "undefined", "NaN", "Infinity", "eval", "isFinite", "isNaN", "parseFloat", "parseInt",
            "decodeURI", "decodeURIComponent", "encodeURI", "encodeURIComponent", "escape", "unescape",
            "String", "Number", "Boolean", "Array", "Object", "Date", "Math", "JSON", "Intl", "RegExp", "Map", "Set",
            "WeakMap", "WeakSet", "WeakRef", "Symbol", "BigInt", "Promise", "Proxy", "Reflect", "Function",
            "Error", "TypeError", "RangeError", "SyntaxError", "ReferenceError", "EvalError", "URIError", "AggregateError",
            "ArrayBuffer", "DataView", "Int8Array", "Uint8Array", "Uint8ClampedArray", "Int16Array", "Uint16Array",
            "Int32Array", "Uint32Array", "Float32Array", "Float64Array", "BigInt64Array", "BigUint64Array", "Float16Array",
            "SharedArrayBuffer", "Atomics", "Iterator", "FinalizationRegistry", "DisposableStack", "AsyncDisposableStack",
            "SuppressedError", "Temporal", "arguments",
            // The global object inherits Object.prototype, so Elsa 3 ran these bare calls natively too.
            "toString", "toLocaleString", "valueOf", "hasOwnProperty", "isPrototypeOf", "propertyIsEnumerable", "constructor",
            "__defineGetter__", "__defineSetter__", "__lookupGetter__", "__lookupSetter__", "__proto__",
        };

        /// <summary>
        /// Names never matched to a host function (#5664): the Elsa 3 and Elsa 4 built-ins the converter converts itself,
        /// the setters, <c>getOutputFrom</c>, the outcome setters and instance-state helpers, the CLR, lodash and moment globals, the read roots
        /// (<c>variables</c>, <c>args</c>, …) and the standard JavaScript globals. The other Elsa 3 functions it refuses
        /// (byte and stream helpers, <c>getConfig</c>, the definition readers, <c>getLastResult</c>) are matched. A host
        /// function with one of them as its member name does not take it over, and a reference to one is not refused as a
        /// replaced function.
        /// </summary>
        private static readonly HashSet<string> NeverMatchedGlobals = new(
            PureGlobalCalls
                .Concat(Elsa3JavaScriptNames.Elsa4BuiltIns)
                .Concat(["toJson", "setOutcome", "setOutcomes", "Date", "getVariable", "setVariable", "getInput", "getOutputFrom"])
                .Concat(StateSetters).Concat(StateGetters).Concat(SetterCalls)
                .Concat(InlineHelpers.Keys).Concat(InstanceMembers.Keys)
                .Concat(ElsaThreeGlobals).Concat(ClrNamespaceRoots).Concat(NativeJavaScriptGlobals).Concat(JavaScriptBuiltInFunctions.ReadRoots),
            StringComparer.Ordinal);

        /// <summary>The refusal of an Elsa 3 global Elsa 4 does not have; the name counts as refused (<see cref="RefusedGlobalNames"/>).</summary>
        private Elsa3ExpressionRewriteIssue UnavailableGlobal(string name)
        {
            RefusedGlobalNames.Add(name);
            return UnavailableGlobalIssue(name);
        }

        private static Elsa3ExpressionRewriteIssue UnavailableGlobalIssue(string name) => new(
            Elsa3ImportDiagnosticCodes.ForbiddenCapability,
            $"JavaScript uses '{name}', which the Elsa 4 JavaScript engine does not provide.",
            name switch
            {
                "DateTime" or "DateTimeOffset" => TimeGuidance,
                "Guid" => GuidGuidance,
                "Random" => UniqueValueGuidance,
                _ => "In Elsa 3, pass the value in as a workflow input, or compute it in an activity and let the script read the activity's result, and run the migration again.",
            });

        private const string TimeGuidance =
            "Elsa 4 expression values are JSON and expressions have no .NET types. Use JavaScript's Date or Temporal (for example Date.now() or new Date().toISOString()) in the Elsa 3 workflow before import.";

        private const string UniqueValueGuidance =
            "Elsa 4 expressions have no .NET types. Use newGuid() for a GUID, or Math.random() for a random number, in the Elsa 3 workflow before import.";

        private const string GuidGuidance =
            "Elsa 4 expressions have no .NET types. In the Elsa 3 workflow, take a GUID's text where it is created: " +
            "Guid.NewGuid().ToString() or newGuidString() for the 36-character text, Guid.NewGuid().ToString('N') for its 32 hex digits, " +
            "Guid.Parse(text).ToString() or `${parseGuid(text)}` for a parsed GUID's text (parseGuid(text) itself gave a Guid in Elsa 3). " +
            "Never keep the Guid itself as a value, and build another form from the text (for example '{' + newGuidString() + '}'), before import.";

        /// <summary>
        /// Elsa 3 registered <c>System.Guid</c> as a type, and Jint resolved its members in PascalCase and camelCase (#6311).
        /// <c>Guid.NewGuid()</c>, <c>Guid.Parse(text)</c> and Elsa 3's own <c>newGuid()</c> and <c>parseGuid(text)</c> gave a
        /// live .NET Guid. Its text, the 36-character "D" form, is what Elsa 4's <c>newGuidString()</c> and
        /// <c>parseGuid(text)</c> give. <c>ToString()</c> with no format, "D" or "" was that text, and "N" was that text
        /// without its hyphens; .NET reads the format letter in either case. A GUID kept as a value converts where
        /// <see cref="Elsa3GuidFlow"/> can follow it. Any other format, and any other <c>Guid</c> member, is refused.
        /// </summary>
        private bool TryConvertGuidCall(CallExpression call)
        {
            if (call.Callee is MemberExpression { Computed: false, Property: Identifier { Name: "ToString" or "toString" } format } formatted)
            {
                var created = formatted.Object as CallExpression;
                var createdByType = created is not null && (IsGuidMemberCall(created, Elsa3GuidFlow.IsNewGuid) || IsGuidParse(created));
                if (createdByType || Guids.OriginOf(formatted.Object) is not null)
                {
                    if (GuidFormatHasHyphens(call) is not { } hyphens)
                    {
                        RefuseGuid(createdByType ? Elsa3GuidOrigin.Type : Guids.OriginOf(formatted.Object)!.Value,
                            "JavaScript formats a .NET Guid from 'Guid', newGuid() or parseGuid(text) in the script in a way the Elsa 4 JavaScript engine does not provide: only ToString() " +
                            "with no argument, or with the literal format \"D\", \"N\" (in either case) or \"\", converts.");
                        if (createdByType)
                            VisitArguments(created!);
                        VisitArguments(call);
                        return true;
                    }

                    var suffix = hyphens ? string.Empty : ".replaceAll('-', '')";
                    if (createdByType)
                        ConvertCreatedGuidText(call, created!, suffix);
                    else
                    {
                        AddGuidEdits(null, [new SourceEdit(format.Start, call.End, "toString()" + suffix)]);
                        Visit(formatted.Object);
                    }
                    return true;
                }
            }

            if (!IsGuidMemberCall(call, Elsa3GuidFlow.IsNewGuid) && !IsGuidParse(call))
                return false;

            if (!Guids.IsFollowed(call))
            {
                RefuseKeptGuid(Elsa3GuidOrigin.Type);
                VisitArguments(call);
                return true;
            }

            if (call.Arguments.Count == 0)
            {
                ConvertGuidCall(call, JavaScriptBuiltInFunctions.NewGuid, $"{JavaScriptBuiltInFunctions.NewGuid}()");
                return true;
            }

            AddGuidEdits(JavaScriptBuiltInFunctions.ParseGuid, [new SourceEdit(call.Callee.Start, call.Callee.End, JavaScriptBuiltInFunctions.ParseGuid)]);
            WrapGuidTextArgument(call.Arguments[0]);
            return true;
        }

        /// <summary>Whether a Guid's text in the format this <c>toString</c> call asks for has hyphens; null for a format that does not convert.</summary>
        private static bool? GuidFormatHasHyphens(CallExpression call) => call.Arguments.Count switch
        {
            0 => true,
            1 when call.Arguments[0] is Literal { Value: "" or "D" or "d" } => true,
            1 when call.Arguments[0] is Literal { Value: "N" or "n" } => false,
            _ => null,
        };

        /// <summary><c>Guid.NewGuid().ToString(…)</c> and <c>Guid.Parse(text).ToString(…)</c>.</summary>
        private void ConvertCreatedGuidText(CallExpression call, CallExpression created, string suffix)
        {
            if (created.Arguments.Count == 0)
            {
                ConvertGuidCall(call, JavaScriptBuiltInFunctions.NewGuidString, $"{JavaScriptBuiltInFunctions.NewGuidString}(){suffix}");
                return;
            }

            // A template literal is text the .NET-usage analysis does not take for the GUID parseGuid returns.
            var text = created.Arguments[0];
            AddGuidEdits(JavaScriptBuiltInFunctions.ParseGuid,
            [
                new SourceEdit(call.Start, text.Start, $"`${{{JavaScriptBuiltInFunctions.ParseGuid}("),
                new SourceEdit(text.End, call.End, $")}}`{suffix}"),
            ]);
            WrapGuidTextArgument(text);
        }

        /// <summary>
        /// #6411: refuses a GUID that leaves what the conversion can follow. One from Elsa 3's own functions is refused only
        /// where the script would give another result: its text is what Elsa 3 gave wherever the value leaves the script as data.
        /// </summary>
        private void RefuseUnfollowedGuid(Node node)
        {
            if (Guids.OriginOf(node) is not { } origin || Guids.IsFollowed(node))
                return;
            if (origin == Elsa3GuidOrigin.Type || Guids.IsUsedAsObject(node) || Guids.FormatsUnknownValue)
                RefuseKeptGuid(origin);
        }

        private void RefuseKeptGuid(Elsa3GuidOrigin origin) => RefuseGuid(origin,
            "JavaScript keeps a .NET Guid from 'Guid', newGuid() or parseGuid(text) as a value in the script instead of turning it into text at once. Elsa 4 values are JSON, " +
            "where a GUID is only its text, and a later use of the value, such as toString('N'), would not give the text Elsa 3 gave.");

        private bool _refusedGuid;

        private void RefuseGuid(Elsa3GuidOrigin origin, string message)
        {
            RefusedGlobalNames.UnionWith(["Guid", JavaScriptBuiltInFunctions.NewGuid, JavaScriptBuiltInFunctions.ParseGuid]);
            if (_refusedGuid)
                return;
            _refusedGuid = true;
            Issues.Add(new Elsa3ExpressionRewriteIssue(
                origin == Elsa3GuidOrigin.Type ? Elsa3ImportDiagnosticCodes.ForbiddenCapability : Elsa3ImportDiagnosticCodes.DotNetMemberUsage,
                message, GuidGuidance));
        }

        /// <summary>
        /// Visits the argument of <c>Guid.Parse</c>. Jint turned it into text first (an object through its
        /// <c>toString</c>), while <c>parseGuid</c> takes only text or a number, so an argument that is not literal text is
        /// wrapped in a template literal, which converts it the same way. Of the insertions at one offset, ApplyEdits puts
        /// the one added last leftmost, so the wrap opens after and closes before the argument's own edits are added.
        /// </summary>
        private void WrapGuidTextArgument(Node text)
        {
            var wrap = text is not (Literal { Value: string } or TemplateLiteral);
            if (wrap)
                AddGuidWrapEdit(new SourceEdit(text.End, text.End, "}`"));
            Visit(text);
            if (wrap)
                AddGuidWrapEdit(new SourceEdit(text.Start, text.Start, "`${"));
        }

        private void AddGuidWrapEdit(SourceEdit edit)
        {
            GuidAnalysisEdits.Add(edit);
            if (!IsDeclared(JavaScriptBuiltInFunctions.ParseGuid))
                Edits.Add(edit);
        }

        private bool IsGuidParse(CallExpression call) => IsGuidMemberCall(call, Elsa3GuidFlow.IsParse);

        private bool IsGuidMemberCall(CallExpression call, Func<CallExpression, bool> isMember) => isMember(call) && !IsDeclared("Guid");

        private void ConvertGuidCall(CallExpression call, string builtIn, string replacement) =>
            AddGuidEdits(builtIn, [new SourceEdit(call.Start, call.End, replacement)]);

        /// <summary>
        /// A converted Guid use. A script that declares the name of the built-in the edits add is ambiguous; either way the
        /// edits also go to <see cref="GuidAnalysisEdits"/>.
        /// </summary>
        private void AddGuidEdits(string? builtIn, SourceEdit[] edits)
        {
            GuidAnalysisEdits.AddRange(edits);
            if (builtIn is not null && IsDeclared(builtIn))
                Issues.Add(AmbiguousGuidBuiltIn(builtIn));
            else
                Edits.AddRange(edits);
        }

        private static Elsa3ExpressionRewriteIssue AmbiguousGuidBuiltIn(string builtIn) => new(
            Elsa3ImportDiagnosticCodes.AmbiguousReference,
            $"JavaScript declares its own '{builtIn}'. The converter turns the script's use of 'Guid' into the Elsa 4 built-in function '{builtIn}', which the script's own declaration would hide.",
            "In Elsa 3, give the script's own declaration another name everywhere the script uses it, and run the migration again.");

        private const string DataGuidance =
            "Elsa 4 scripts have no streams. Read an uploaded file's bytes as streamToBytes(file.openReadStream()), which converts to fileToBytes(file), or move the conversion into an activity, before import.";

        private const string OpenReadStream = "openReadStream";

        private static Elsa3ExpressionRewriteIssue OpenReadStreamUsage() => new(
            Elsa3ImportDiagnosticCodes.DotNetMemberUsage,
            "JavaScript uses an uploaded file's openReadStream() other than as streamToBytes(file.openReadStream()) or streamToBase64(file.openReadStream()). Elsa 4 scripts have no streams.",
            "In the Elsa 3 workflow, read the bytes directly as streamToBytes(file.openReadStream()) (it converts to fileToBytes(file)) before import.");

        /// <summary>
        /// <c>streamToBytes(f.openReadStream())</c> becomes <c>fileToBytes(f)</c>, and <c>streamToBase64(f.openReadStream())</c>
        /// becomes <c>bytesToBase64(fileToBytes(f))</c> (spec 1247 D4). It matches the call shape whatever <c>f</c> is: in an
        /// Elsa 3 script only an uploaded file had <c>openReadStream()</c>, and when <c>f</c> is no file at run time,
        /// <c>fileToBytes</c> fails naming itself, as Elsa 3 failed on the missing member.
        /// </summary>
        private bool TryConvertFileStreamRead(CallExpression call, Identifier callee)
        {
            if (callee.Name is not ("streamToBytes" or "streamToBase64") || call.Arguments.Count != 1 ||
                call.Arguments[0] is not CallExpression
                {
                    Callee: MemberExpression { Computed: false, Property: Identifier { Name: OpenReadStream } } stream,
                    Arguments.Count: 0
                } ||
                // A comma expression's parentheses are outside its range: moved into a call, it would become two arguments.
                stream.Object is SequenceExpression)
                return false;

            if (IsDeclared(JavaScriptBuiltInFunctions.FileToBytes) || callee.Name == "streamToBase64" && IsDeclared(JavaScriptBuiltInFunctions.BytesToBase64))
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.AmbiguousReference,
                    $"JavaScript declares its own '{JavaScriptBuiltInFunctions.FileToBytes}' or '{JavaScriptBuiltInFunctions.BytesToBase64}'. The converter turns '{callee.Name}(file.openReadStream())' into those Elsa 4 built-in functions, which the script's own declaration would hide.",
                    "In Elsa 3, give the script's own declaration another name everywhere the script uses it, and run the migration again."));
                VisitArguments(call);
                return true;
            }

            var receiver = stream.Object;
            var (prefix, suffix) = callee.Name == "streamToBytes"
                ? ($"{JavaScriptBuiltInFunctions.FileToBytes}(", ")")
                : ($"{JavaScriptBuiltInFunctions.BytesToBase64}({JavaScriptBuiltInFunctions.FileToBytes}(", "))");
            Edits.Add(new SourceEdit(call.Start, receiver.Start, prefix));
            Edits.Add(new SourceEdit(receiver.End, call.End, suffix));
            Visit(receiver);
            return true;
        }

        private const string InstanceGuidance =
            "Elsa 4 expressions can read only the correlation ID and the instance ID of a workflow instance. Pass the value in as a workflow input, or move the operation into an activity, before import.";

        private const string OutcomeGuidance =
            "Only a RunJavaScript script selects outcomes in Elsa 4. In the Elsa 3 workflow, move the call into a RunJavaScript, or route with a Decision or Switch activity, before import.";

        private const string Elsa4CompleteName = "complete";

        /// <summary>
        /// Elsa 3 host functions Elsa 4 cannot run the same, each with what to change in the Elsa 3 workflow
        /// (spec 247 contracts/javascript-conversion.md, "Refused"). The code stays VF-IMP-005. The GUID family,
        /// <c>parseGuid</c> and the Base64 pair are Elsa 4 built-ins and convert as written; <c>toJson</c> becomes
        /// <c>JSON.stringify</c> with a warning (spec 1223 FR-009, FR-014; supersedes spec 247 R-6 for them).
        /// </summary>
        private static readonly Dictionary<string, (string Message, string Guidance)> RefusedHostFunctions = new(StringComparer.Ordinal)
        {
            ["setOutcome"] = ("JavaScript calls 'setOutcome', which sets an Elsa 3 script outcome.", OutcomeGuidance),
            ["setOutcomes"] = ("JavaScript calls 'setOutcomes', which sets Elsa 3 script outcomes.", OutcomeGuidance),
            ["streamToBytes"] = ("JavaScript calls 'streamToBytes' on something other than an uploaded file's openReadStream().", DataGuidance),
            ["streamToBase64"] = ("JavaScript calls 'streamToBase64' on something other than an uploaded file's openReadStream().", DataGuidance),
            ["getConfig"] = ("JavaScript calls 'getConfig', which reads host configuration.",
                "Pass the setting in as a workflow input before import."),
            ["getWorkflowDefinitionId"] = ("JavaScript calls 'getWorkflowDefinitionId'.", InstanceGuidance),
            ["getWorkflowDefinitionVersionId"] = ("JavaScript calls 'getWorkflowDefinitionVersionId'.", InstanceGuidance),
            ["getWorkflowDefinitionVersion"] = ("JavaScript calls 'getWorkflowDefinitionVersion'.", InstanceGuidance),
            ["getWorkflowInstanceName"] = ("JavaScript calls 'getWorkflowInstanceName'.", InstanceGuidance),
            ["setWorkflowInstanceName"] = ("JavaScript calls 'setWorkflowInstanceName', which changes the workflow instance.",
                "Use a Set Name activity in the Elsa 3 workflow before import."),
            ["setCorrelationId"] = ("JavaScript calls 'setCorrelationId', which changes the workflow instance.",
                "Use a Correlate activity in the Elsa 3 workflow before import."),
            ["getLastResult"] = ("JavaScript calls 'getLastResult', which reads whichever activity ran last.",
                "Capture the producing activity's output into a variable and read that variable before import."),
        };

        /// <summary>
        /// The names declared in the scopes enclosing the node being visited, innermost last. A reference to one of them
        /// is a local value, not an Elsa 3 global. Scopes follow JavaScript: <c>var</c> and parameters belong to their
        /// function (or the script), <c>let</c>, <c>const</c>, classes and function declarations to their block, and a
        /// catch variable to its clause.
        /// </summary>
        private readonly List<HashSet<string>> _scopes = [];

        private bool IsDeclared(string name) => _scopes.Any(scope => scope.Contains(name));

        /// <summary>
        /// The name in scope that <paramref name="name"/> most likely misspells: the same letters in another casing, or
        /// one or two edits away for a name of four characters or more. Null when there is none, or more than one.
        /// </summary>
        private string? NearestDeclared(string name)
        {
            var declared = _scopes.SelectMany(scope => scope).Distinct(StringComparer.Ordinal).ToArray();
            var sameLetters = declared.Where(candidate => candidate.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (sameLetters.Length > 0)
                return sameLetters.Length == 1 ? sameLetters[0] : null;
            if (name.Length < 4)
                return null;
            var close = declared.Where(candidate => candidate.Length >= 4 && EditDistance(candidate, name) <= 2).ToArray();
            return close.Length == 1 ? close[0] : null;

            static int EditDistance(string left, string right)
            {
                if (Math.Abs(left.Length - right.Length) > 2)
                    return int.MaxValue;
                var previous = Enumerable.Range(0, right.Length + 1).ToArray();
                for (var row = 1; row <= left.Length; row++)
                {
                    var current = new int[right.Length + 1];
                    current[0] = row;
                    for (var column = 1; column <= right.Length; column++)
                        current[column] = Math.Min(Math.Min(current[column - 1], previous[column]) + 1,
                            previous[column - 1] + (char.ToLowerInvariant(left[row - 1]) == char.ToLowerInvariant(right[column - 1]) ? 0 : 1));
                    previous = current;
                }

                return previous[right.Length];
            }
        }

        private bool IsNondeterministicMember(Node node) =>
            node is MemberExpression member && IsNondeterministicCall(member);

        private bool IsUnavailableGlobal(string name) => ElsaThreeGlobals.Contains(name) && !IsDeclared(name);

        /// <summary>
        /// The non-arrow functions (and class bodies) enclosing the node being visited, innermost last. Each owns its
        /// own <c>this</c> and <c>arguments</c>; arrow functions share their enclosing one's (spec 262 R-6).
        /// </summary>
        private readonly List<FunctionContext> _functions = [];
        private readonly List<Node> _syntaxParents = [];

        public void Visit(Node node)
        {
            var scope = CachedScope(node);
            if (scope is not null)
            {
                _scopes.Add(scope);
                if (scope.Contains(Elsa4CompleteName))
                    DeclaresComplete = true;
            }
            var function = node switch
            {
                IFunction and not ArrowFunctionExpression => new FunctionContext(((IFunction)node).Params),
                ClassBody => new FunctionContext([]),
                _ => null,
            };
            if (function is not null)
                _functions.Add(function);
            var parent = _syntaxParents.LastOrDefault();
            _syntaxParents.Add(node);
            try
            {
                // A bare native helper reference can be aliased without being a direct host-function call.
                // Reflection also allows computed access to that helper. Record this separately so
                // newly enabled Switch bodies cannot claim proven outcome safety from setter names alone.
                if (node is Identifier { Name: "complete" or "Reflect" } identifier
                    && IsValueReference(identifier, parent) && !IsDeclared(identifier.Name))
                    MayAccessNativeCompletion = true;
                if (node is ObjectPattern pattern && pattern.Properties.OfType<Property>().Any(property =>
                    MightSelectCompletionCapability(property.Key, property.Computed)))
                    MayAccessNativeCompletion = true;
                RefuseHiddenAccess(node, parent);
                RefuseUnfollowedGuid(node);
                if (node is MemberExpression member)
                {
                    var name = FixedKey(member);
                    var dataVariableRead = member.Object is Identifier { Name: "variables" } && !IsDeclared("variables");
                    // An unresolved property can select a prototype constructor and be passed/aliased before
                    // invocation. Numeric literal indexes and named data properties cannot select that capability.
                    var knownKey = member.Property is Literal { Value: string or double or int or long };
                    if (IsCompletionCapabilityKey(name)
                        || member.Computed && !knownKey && !dataVariableRead
                        )
                        MayAccessNativeCompletion = true;
                }
                VisitNode(node);
            }
            finally
            {
                _syntaxParents.RemoveAt(_syntaxParents.Count - 1);
                if (function is not null)
                {
                    _functions.RemoveAt(_functions.Count - 1);
                    // Elsa 3's sloppy functions kept arguments and simple parameters linked; Elsa 4's strict ones do not.
                    if (function.ReadsArguments)
                    {
                        foreach (var target in function.Writes)
                            Issues.Add(AliasedArgumentWrite(target));
                    }
                }
                if (scope is not null)
                    _scopes.RemoveAt(_scopes.Count - 1);
            }
        }

        /// <summary>
        /// #6433: refuses a way to a variable, input or activity output that the conversion does not see: the global object, a
        /// member of a function's <c>this</c>, a <c>var</c> that kept the global of its name in Elsa 3, and code built when the
        /// script runs. A reader used as a value is refused where its identifier is visited.
        /// </summary>
        private void RefuseHiddenAccess(Node node, Node? parent)
        {
            switch (node)
            {
                case Identifier { Name: "globalThis" } root when IsValueReference(root, parent) && !IsDeclared(root.Name) && !IsTypeOfOperand(root):
                    RefuseHidden(root.Name, DynamicIssue("JavaScript uses 'globalThis', the object that holds every global function and value, so the converter cannot tell which value is read through it."));
                    break;
                case Identifier { Name: "eval" or "Function" } builder when IsValueReference(builder, parent) && !IsDeclared(builder.Name) && !IsInspected(builder):
                    RefuseHidden(builder.Name, CodeBuiltAtRunTime(builder.Name));
                    break;
                case MemberExpression member when FixedKey(member) == "constructor" && !IsInspected(member) && !IsAssigned(member):
                case ObjectPattern pattern when pattern.Properties.OfType<Property>().Any(property => FixedKey(property) == "constructor"):
                    RefuseHidden("constructor", CodeBuiltAtRunTime("constructor"));
                    break;
                case MemberExpression { Object: ThisExpression } member when _functions.Count > 0 && FixedKey(member) is { } key && IsWorkflowAccess(key) && !ThisDefines(key):
                    RefuseHidden($"this.{key}", DynamicIssue($"JavaScript reads '{key}' through 'this', which was the object that holds every global function and value in Elsa 3. In Elsa 4 'this' is not that object there."));
                    break;
                case VariableDeclaration { Kind: VariableDeclarationKind.Var } declaration when IsAtScriptLevel():
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var declarator in declaration.Declarations)
                        CollectBindings(declarator.Id, names);
                    foreach (var name in names.Where(IsWorkflowAccess))
                        RefuseHidden(name, GeneratedAccessorIssue(name) ?? DynamicIssue(
                            $"JavaScript declares 'var {name}'. In Elsa 3 '{name}' was already a global function or value, and a 'var' of that name kept it until the script assigned another; in Elsa 4 the 'var' is a new, empty value. Give the script's own value another name."));
                    break;
            }
        }

        /// <summary>
        /// Whether <c>this</c> at the node being visited is an object or class instance of the script that defines
        /// <paramref name="key"/>: the nearest function with a <c>this</c> of its own is a member of an object or class that does.
        /// </summary>
        private bool ThisDefines(string key)
        {
            var function = _syntaxParents.FindLastIndex(node => node is ClassBody or IFunction and not ArrowFunctionExpression);
            var owner = function < 0 ? null
                : _syntaxParents[function] is ClassBody body ? body
                : function > 1 && _syntaxParents[function - 1] is Property or MethodDefinition or PropertyDefinition ? _syntaxParents[function - 2]
                : null;
            return owner is not null && DefinedMembers(owner).Contains(key);
        }

        private readonly HashSet<string> _reportedHiddenAccess = new(StringComparer.Ordinal);

        private void RefuseHidden(string construct, Elsa3ExpressionRewriteIssue issue)
        {
            if (_reportedHiddenAccess.Add(construct))
                Issues.Add(issue);
        }

        private static Elsa3ExpressionRewriteIssue CodeBuiltAtRunTime(string construct) => new(
            Elsa3ImportDiagnosticCodes.ForbiddenCapability,
            $"JavaScript uses '{construct}', which can build code from text when the script runs. The converter cannot see which values that code reads or writes.",
            "In Elsa 3, write the code itself in the script instead of building it from text, and run the migration again. " +
            "To look at a value's type, use 'instanceof' or 'typeof', or compare '.constructor' directly.");

        /// <summary>Whether Elsa 3 had a global function or value under <paramref name="name"/> that reads or writes the workflow's values.</summary>
        private bool IsWorkflowAccess(string name) => WorkflowGlobals.Contains(name) || ClashesWithGeneratedAccessor(name);

        private static readonly HashSet<string> WorkflowGlobals = new(
            new[] { "variables", "getVariable", "getInput", "getOutputFrom" }.Concat(SetterCalls).Concat(StateSetters).Concat(StateGetters).Concat(InstanceMembers.Keys),
            StringComparer.Ordinal);

        /// <summary>Whether the script only looks at the function being visited (its type, name or identity), so it neither calls it nor hands it on.</summary>
        private bool IsInspected(Node node)
        {
            var index = _syntaxParents.Count - 2;
            while (index >= 0 && _syntaxParents[index] is ChainExpression)
                index--;
            return index >= 0 && _syntaxParents[index] switch
            {
                UnaryExpression { Operator: Operator.TypeOf } => true,
                BinaryExpression { Operator: Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality or Operator.InstanceOf } => true,
                MemberExpression owner => ReferenceEquals(owner.Object, node) && FixedKey(owner) is not (null or "call" or "apply" or "bind"),
                _ => false
            };
        }

        /// <summary>
        /// Whether a <c>var</c> being visited was a global one in Elsa 3. The conversion may have wrapped the script in
        /// functions of its own, each <c>(() => { … })()</c>, so those count as the script's own level.
        /// </summary>
        private bool IsAtScriptLevel()
        {
            for (var index = _syntaxParents.Count - 1; index >= 0; index--)
            {
                if (_syntaxParents[index] is StaticBlock ||
                    _syntaxParents[index] is IFunction function &&
                    !(function is ArrowFunctionExpression { Params.Count: 0 } wrapper && index > 0 &&
                      _syntaxParents[index - 1] is CallExpression call && ReferenceEquals(call.Callee, wrapper)))
                    return false;
            }
            return true;
        }

        private bool IsAssigned(MemberExpression member) =>
            _syntaxParents.Count >= 2 && _syntaxParents[^2] is AssignmentExpression assignment && ReferenceEquals(assignment.Left, member);

        private static bool MightSelectCompletionCapability(Node key, bool computed) => key switch
        {
            Identifier identifier when !computed => IsCompletionCapabilityKey(identifier.Name),
            Literal { Value: string name } => IsCompletionCapabilityKey(name),
            Literal { Value: double or int or long } => false,
            _ => true
        };

        private static bool IsCompletionCapabilityKey(string? name) => name is "constructor" or "__proto__"
            or "getPrototypeOf" or "getOwnPropertyDescriptor" or "getOwnPropertyDescriptors";

        private sealed class FunctionContext(IEnumerable<Node> parameters)
        {
            public HashSet<string> Parameters { get; } = CollectParameters(parameters);
            public bool ReadsArguments { get; set; }
            public SortedSet<string> Writes { get; } = new(StringComparer.Ordinal);

            private static HashSet<string> CollectParameters(IEnumerable<Node> parameters)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var parameter in parameters)
                    CollectBindings(parameter, names);
                return names;
            }
        }

        /// <summary>
        /// Records what Elsa 3's sloppy mode treated differently from Elsa 4's strict mode around <c>this</c> and
        /// <c>arguments</c> (spec 262 R-6): either refused here (outside every function) or noted on the enclosing
        /// function, which refuses its writes when it pops if it also read <c>arguments</c>.
        /// </summary>
        private void CheckThisAndArguments(Node node)
        {
            var function = _functions.Count > 0 ? _functions[^1] : null;
            if (node is ThisExpression && function is null)
                Issues.Add(TopLevelThis);

            if (node is Identifier { Name: "arguments" } && !IsDeclared("arguments"))
            {
                if (function is null)
                    Issues.Add(TopLevelArguments);
                else
                    function.ReadsArguments = true;
            }

            if (function is null)
                return;

            var target = node switch
            {
                AssignmentExpression assignment => assignment.Left,
                UpdateExpression update => update.Argument,
                _ => null,
            };
            if (target is MemberExpression { Object: Identifier { Name: "arguments" } })
                function.Writes.Add("arguments[…]");
            foreach (var written in WrittenNames(node).Where(function.Parameters.Contains))
                function.Writes.Add(written);
        }

        private static readonly Elsa3ExpressionRewriteIssue TopLevelThis = new(
            Elsa3ImportDiagnosticCodes.UnsupportedShape,
            "JavaScript uses 'this' outside a function. In Elsa 3 it was the script engine's global object, which Elsa 4 does not have.",
            "Read the value through getVariable or getInput, or a local variable, instead of this, before import.");

        private static readonly Elsa3ExpressionRewriteIssue TopLevelArguments = new(
            Elsa3ImportDiagnosticCodes.UnsupportedShape,
            "JavaScript uses 'arguments' outside a function. Elsa 3 failed there; Elsa 4 would return an empty value.",
            "Remove the reference to arguments in the Elsa 3 workflow before import.");

        private static Elsa3ExpressionRewriteIssue AliasedArgumentWrite(string target) => new(
            Elsa3ImportDiagnosticCodes.UnsupportedShape,
            $"JavaScript changes '{target}' in a function that reads 'arguments'. Elsa 3 kept arguments and parameters linked; Elsa 4 runs in strict mode, where they are not.",
            "Copy the value into a local let variable and change that, in the Elsa 3 workflow, before import.");

        private static HashSet<string>? ScopeOf(Node node)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            switch (node)
            {
                case Script script:
                    CollectVarDeclarations(script, names);
                    CollectLexicalDeclarations(script.Body, names);
                    break;
                case IFunction function:
                    if (function.Id is { } functionId)
                        CollectBindings(functionId, names);
                    foreach (var parameter in function.Params)
                        CollectBindings(parameter, names);
                    break;
                // A class static block is its own var scope.
                case StaticBlock staticBlock:
                    CollectVarDeclarations(staticBlock, names);
                    CollectLexicalDeclarations(staticBlock.Body, names);
                    break;
                case BlockStatement block:
                    CollectLexicalDeclarations(block.Body, names);
                    break;
                case SwitchStatement switchStatement:
                    CollectLexicalDeclarations(switchStatement.Cases.SelectMany(@case => @case.Consequent), names);
                    break;
                case CatchClause { Param: { } caught }:
                    CollectBindings(caught, names);
                    break;
                case ForStatement { Init: VariableDeclaration declaration }:
                    CollectLexicalDeclaration(declaration, names);
                    break;
                case ForInStatement { Left: VariableDeclaration declaration }:
                    CollectLexicalDeclaration(declaration, names);
                    break;
                case ForOfStatement { Left: VariableDeclaration declaration }:
                    CollectLexicalDeclaration(declaration, names);
                    break;
                case ClassExpression { Id: { } classId }:
                    CollectBindings(classId, names);
                    break;
                default:
                    return null;
            }

            return names;
        }

        /// <summary>The <c>var</c> declarations of a function or script body, which do not reach into nested functions.</summary>
        private static void CollectVarDeclarations(Node node, HashSet<string> names)
        {
            foreach (var child in node.ChildNodes)
            {
                if (child is IFunction or StaticBlock)
                    continue;
                if (child is VariableDeclaration { Kind: VariableDeclarationKind.Var } declaration)
                {
                    foreach (var declarator in declaration.Declarations)
                        CollectBindings(declarator.Id, names);
                }

                CollectVarDeclarations(child, names);
            }
        }

        private static void CollectLexicalDeclarations(IEnumerable<Node> statements, HashSet<string> names)
        {
            foreach (var statement in statements)
            {
                switch (statement)
                {
                    case VariableDeclaration declaration:
                        CollectLexicalDeclaration(declaration, names);
                        break;
                    case FunctionDeclaration { Id: { } functionId }:
                        CollectBindings(functionId, names);
                        break;
                    case ClassDeclaration { Id: { } classId }:
                        CollectBindings(classId, names);
                        break;
                }
            }
        }

        private static void CollectLexicalDeclaration(VariableDeclaration declaration, HashSet<string> names)
        {
            if (declaration.Kind == VariableDeclarationKind.Var)
                return;
            foreach (var declarator in declaration.Declarations)
                CollectBindings(declarator.Id, names);
        }

        public Dictionary<string, ExpressionParameterBinding> Parameters { get; } = new(StringComparer.Ordinal);
        public List<SourceEdit> Edits { get; } = [];

        /// <summary>
        /// The Guid conversions, ambiguous ones included (#6311). When the conversion fails, the .NET-usage analysis reads
        /// the Elsa 3 source with these applied. A converted Guid use is then not refused again as .NET usage, and a .NET
        /// use of its result (<c>Guid.NewGuid().ToString().Substring(0, 8)</c>) still is.
        /// </summary>
        public List<SourceEdit> GuidAnalysisEdits { get; } = [];
        public List<Elsa3ExpressionRewriteIssue> Issues { get; } = [];

        /// <summary>
        /// Adds a refusal of the use <paramref name="at"/>: a missing host function goes to the missing globals, filtered
        /// once the visit is done (spec 1237 FR-016a), any other to <see cref="Issues"/>.
        /// </summary>
        private void Report(Elsa3ExpressionRewriteIssue issue, Node at)
        {
            if (issue.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing)
                AddMissingGlobal(issue, at, at is CallExpression ? GlobalUse.Call : GlobalUse.Value);
            else
                Issues.Add(issue);
        }

        /// <summary>
        /// Visits a refused call's arguments, so the custom globals they use are reported too (spec 1237 FR-016a): refusing
        /// a call never hides a component its arguments need. The callee is not visited: the call's own refusal names it.
        /// </summary>
        private void VisitArguments(CallExpression call)
        {
            foreach (var argument in call.Arguments)
                Visit(argument);
        }

        /// <summary>
        /// Visits the operands of a refused ambient mutation, so the custom globals they use are reported too (spec 1237
        /// FR-016a): the computed keys and reader arguments of the target, in source order, then the assigned value. The
        /// ambient root itself is not visited: the mutation's own refusal names it.
        /// </summary>
        private void VisitMutationOperands(Node mutation, Node target)
        {
            VisitTargetOperands(target);
            if (mutation is AssignmentExpression assignment)
                Visit(assignment.Right);
        }

        private void VisitTargetOperands(Node target)
        {
            switch (target)
            {
                case Identifier:
                    return;
                case MemberExpression member:
                    VisitTargetOperands(member.Object);
                    if (member.Computed)
                        Visit(member.Property);
                    return;
                case CallExpression call when IsAmbientReader(call):
                    VisitArguments(call);
                    return;
                case ChainExpression chain:
                    VisitTargetOperands(chain.Expression);
                    return;
                case ArrayPattern or ObjectPattern or RestElement:
                    foreach (var child in target.ChildNodes)
                        VisitTargetOperands(child);
                    return;
                case Property property:
                    if (property.Computed)
                        Visit(property.Key);
                    VisitTargetOperands(property.Value);
                    return;
                case AssignmentPattern assigned:
                    VisitTargetOperands(assigned.Left);
                    Visit(assigned.Right);
                    return;
                default:
                    Visit(target);
                    return;
            }
        }

        private void VisitNode(Node node)
        {
            var changeTarget = node switch
            {
                AssignmentExpression assignment => assignment.Left,
                UpdateExpression update => update.Argument,
                _ => null,
            };

            // #6230: scripts only read a workflow instance value, so a change through it is refused. It is otherwise visited
            // as usual, so the target's other checks still report: an ambient value it also reaches, an undeclared name,
            // a custom global. In a with statement's body a call may read the with object, which the with statement's
            // refusal covers.
            if (changeTarget is not null && _withBodyDepth == 0 && InstanceReaderOf(changeTarget) is { } instanceChange)
                Issues.Add(InstanceValueChange(instanceChange.Reader, instanceChange.ThroughMember));

            if (changeTarget is not null && TargetReachesAmbientRoot(changeTarget))
            {
                // Spec 1231 FR-032: in a Run JavaScript body, a change to a member of a variable's value
                // (getVariable('order').status = 'Paid') is a member change through variables, written with the step.
                var target = changeTarget;
                _ambiguousMemberTarget = null;
                var memberChange = ConvertsVariableWrites && IsVariableMemberTarget(target);
                if (!memberChange && _ambiguousMemberTarget is { } ambiguous)
                {
                    Issues.Add(ambiguous);
                    VisitMutationOperands(node, target);
                    return;
                }

                if (!memberChange)
                {
                    Issues.Add(AmbientValueChange(AmbientRootText(target) ?? "a value the workflow handed it"));
                    VisitMutationOperands(node, target);
                    return;
                }
            }

            if (node is ExpressionStatement { Expression: CallExpression statementCall } statement && !ReferenceEquals(statement, TrailingStatement))
                _statementCalls.Add(statementCall);

            // Elsa 3's sloppy mode turned a write to an undeclared name into a global; Elsa 4's strict mode throws
            // (spec 262 R-4). The parse cannot see it, so the scopes decide.
            // A with statement is refused itself, as its own issue, so the refusal never hangs on the strict-mode parse
            // that runs only when the visit finds nothing else.
            if (node is WithStatement && !_usesWith)
            {
                _usesWith = true;
                Issues.Add(WithStatementUse);
            }
            foreach (var written in WrittenNames(node).Where(name => !IsDeclared(name)))
            {
                var takesEffect = node switch
                {
                    ForInStatement forIn => forIn.Left.End,
                    ForOfStatement forOf => forOf.Left.End,
                    _ => node.End,
                };
                _undeclaredWrites[written] = _undeclaredWrites.TryGetValue(written, out var earlier) ? Math.Min(earlier, takesEffect) : takesEffect;
                Issues.Add(UndeclaredWrite(written));
            }
            CheckThisAndArguments(node);

            // Names in a with statement's body resolve against its object first, so none of them is known to be a custom
            // global; its object, and the rest of the script, are visited as usual.
            if (node is WithStatement with)
            {
                Visit(with.Object);
                _withBodyDepth++;
                try
                {
                    Visit(with.Body);
                }
                finally
                {
                    _withBodyDepth--;
                }

                return;
            }

            // An uploaded file's stream outside the one form that converts (spec 1247 D4): Elsa 4 has no streams in scripts.
            if (node is MemberExpression { Computed: false, Property: Identifier { Name: OpenReadStream } } stray)
            {
                Issues.Add(OpenReadStreamUsage());
                Visit(stray.Object);
                return;
            }

            // A function the script declares itself is a local call, not an Elsa 3 host function.
            if (node is CallExpression call && call.Callee is Identifier callee && !IsDeclared(callee.Name))
            {
                // A function declared in a block, called outside it, or a .NET namespace import: neither is a custom global.
                if (IsBlockFunctionUse(callee.Name) || ClrNamespaceRoots.Contains(callee.Name))
                {
                    Visit(callee);
                    foreach (var argument in call.Arguments)
                        Visit(argument);
                    return;
                }

                if (StateSetters.Contains(callee.Name) || ConvertsWorkflowState && StateGetters.Contains(callee.Name))
                {
                    ConvertWorkflowState(call, callee);
                    return;
                }

                if (callee.Name == "setVariable")
                {
                    ConvertSetVariable(call);
                    return;
                }

                if (SetterCalls.Contains(callee.Name))
                {
                    Issues.Add(new Elsa3ExpressionRewriteIssue(
                        Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                        $"JavaScript calls '{callee.Name}', which sets a value of the workflow from inside a script. The converter does not convert that call.",
                        MutationGuidance));
                    VisitArguments(call);
                    return;
                }

                var kind = callee.Name switch
                {
                    "getVariable" => Elsa3AmbientReferenceKind.Variable,
                    "getInput" => Elsa3AmbientReferenceKind.WorkflowRequest,
                    _ => (Elsa3AmbientReferenceKind?)null,
                };
                if (kind is not null)
                {
                    if (call.Arguments.Count != 1 || call.Arguments[0] is not Literal { Value: string name })
                    {
                        // Spec 1222 FR-027: an Elsa 3 computed variable read keeps its form, getVariable(expr), and is
                        // served by the Elsa 4 run-time lookup, which resolves the name nearest scope first.
                        if (kind == Elsa3AmbientReferenceKind.Variable && call.Arguments.Count == 1 &&
                            call.Arguments[0] is not SpreadElement)
                        {
                            if (!EnsureRootFree("getVariable", call))
                            {
                                VisitArguments(call);
                                return;
                            }
                            HasComputedVariableRead = true;
                            Visit(call.Arguments[0]);
                            return;
                        }

                        Issues.Add(DynamicIssue($"JavaScript calls '{callee.Name}' with a name that is computed when the script runs, or with other than one argument, so the converter cannot tell which value is read."));
                        VisitArguments(call);
                        return;
                    }

                    AddResolvedEdit(call, kind.Value, name);
                    return;
                }

                if (callee.Name.Equals("getOutputFrom", StringComparison.Ordinal))
                {
                    Issues.Add(DynamicIssue("JavaScript calls 'getOutputFrom', which finds an activity's output by the activity's name when the script runs. The converter does not convert that lookup."));
                    VisitArguments(call);
                    return;
                }

                if (InlineHelpers.TryGetValue(callee.Name, out var inline))
                {
                    if (call.Arguments.Count != 1 || call.Arguments[0] is SpreadElement)
                    {
                        Issues.Add(new Elsa3ExpressionRewriteIssue(
                            Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                            $"JavaScript calls '{callee.Name}' with other than one argument.",
                            "Call it with exactly one argument before import."));
                        VisitArguments(call);
                        return;
                    }

                    if (IsDeclared(inline.Name))
                    {
                        Issues.Add(new Elsa3ExpressionRewriteIssue(
                            Elsa3ImportDiagnosticCodes.AmbiguousReference,
                            $"JavaScript declares its own '{inline.Name}'. The converter turns Elsa 3's '{callee.Name}' into a function named '{inline.Name}', which the script's own declaration would hide.",
                            "In Elsa 3, give the script's own declaration another name everywhere the script uses it, and run the migration again."));
                        VisitArguments(call);
                        return;
                    }

                    _helpers.Add(callee.Name);
                    Edits.Add(new SourceEdit(callee.Start, callee.End, inline.Name));
                    Visit(call.Arguments[0]);
                    return;
                }

                // Instance metadata reads become a declared WorkflowInstance parameter (spec 247 R-4).
                if (InstanceMembers.TryGetValue(callee.Name, out var instance))
                {
                    if (call.Arguments.Count != 0)
                    {
                        Issues.Add(new Elsa3ExpressionRewriteIssue(
                            Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                            $"JavaScript calls '{callee.Name}' with arguments, which it does not take.",
                            "Call it without arguments before import."));
                        VisitArguments(call);
                        return;
                    }

                    // Elsa 3 registered built-ins and generated accessors in an order its source does not fix, so a
                    // variable or input whose accessor has the built-in's name leaves the call ambiguous (R-3).
                    if (RefuseAmbiguousBuiltIn(callee.Name))
                    {
                        return;
                    }

                    var binding = new WorkflowInstanceExpressionParameterBinding(instance.Member);
                    if (!TryAddParameter(Parameters, instance.Parameter, binding, out var collision))
                    {
                        Issues.Add(collision!);
                        return;
                    }

                    Edits.Add(new SourceEdit(call.Start, call.End, $"args.{instance.Parameter}"));
                    return;
                }

                // Reading an uploaded file's bytes through its stream becomes the File built-in (spec 1247 D4).
                if (TryConvertFileStreamRead(call, callee))
                    return;

                // An Elsa 3 custom function the host rebuilt as a prefixed Elsa 4 host function (#5664).
                if (!NeverMatchedGlobals.Contains(callee.Name) && ReplacedGlobals.TryGetValue(callee.Name, out var replacements))
                {
                    ConvertReplacedGlobal(call, callee, replacements);
                    return;
                }

                // Elsa 3 generated get{Name}() per variable and workflow input; the resolver decides which (spec 247 R-2).
                if (TryGetAccessorName(callee.Name, "get", out var accessor) &&
                    (call.Arguments.Count == 0 ||
                     resolve(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedAccessor, accessor)).Succeeded))
                {
                    if (call.Arguments.Count != 0)
                    {
                        Issues.Add(new Elsa3ExpressionRewriteIssue(
                            Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                            $"JavaScript calls '{callee.Name}' with arguments, which no Elsa 3 generated accessor takes.",
                            "Call the accessor without arguments before import."));
                        VisitArguments(call);
                        return;
                    }

                    // No variable or input has this getter: a custom global, unless no host function may take the name over.
                    if (resolve(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedAccessor, accessor)) is { NoSource: true, Issue: { } missing } &&
                        missing.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing && !CanBeMatched(callee.Name))
                    {
                        Issues.Add(missing with { Code = Elsa3ImportDiagnosticCodes.ForbiddenCapability, Metadata = null });
                        return;
                    }

                    AddResolvedEdit(call, Elsa3AmbientReferenceKind.GeneratedAccessor, accessor);
                    return;
                }

                var setterResolution = TryGetAccessorName(callee.Name, "set", out var setter)
                    ? resolve(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedSetter, setter))
                    : null;
                // Where no variable write converts (an input expression), a generated setter is refused as
                // a write whether or not it resolves to one variable.
                if (setterResolution is { Succeeded: true } or { NoSource: false } && !ConvertsVariableWrites)
                {
                    Issues.Add(new Elsa3ExpressionRewriteIssue(
                        Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                        $"JavaScript calls '{callee.Name}', the function Elsa 3 generated to set a workflow variable; an Elsa 4 input expression only reads.",
                        VariableWriteGuidance));
                    VisitArguments(call);
                    return;
                }

                if (setterResolution is { Succeeded: true })
                {
                    if (call.Arguments.Count != 1 || call.Arguments[0] is SpreadElement)
                    {
                        Issues.Add(new Elsa3ExpressionRewriteIssue(
                            Elsa3ImportDiagnosticCodes.UnsupportedShape,
                            $"JavaScript calls generated setter '{callee.Name}' with other than one value.",
                            "Call the setter with exactly the value to set before import."));
                        VisitArguments(call);
                        return;
                    }

                    ConvertSetter(call, Elsa3AmbientReferenceKind.GeneratedSetter, setter, callee.Name, call.Arguments[0]);
                    return;
                }

                // Elsa 3 generated the setter but it does not resolve to one variable (two variables of the name, a capture).
                if (setterResolution is { Succeeded: false, NoSource: false })
                {
                    Report(setterResolution.Issue!, call);
                    VisitArguments(call);
                    return;
                }

                // Workflow inputs are read-only: Elsa 3 generated get{Input} but no set{Input}, so the call ran no setter.
                if (setterResolution is { NoSource: true } && !NeverMatchedGlobals.Contains(callee.Name) &&
                    resolve(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedAccessor, setter)) is
                        { Succeeded: true, Binding: WorkflowRequestExpressionParameterBinding })
                {
                    // Elsa 3 generated no setter for an input, so a call that ran there was a custom global: a component.
                    AddMissingGlobal(Elsa3ExpressionRewriteIssue.HostFunctionMissing(
                        callee.Name,
                        $"JavaScript calls '{callee.Name}', but '{setter}' is a workflow input, which is read-only: Elsa 3 generated no setter for it.",
                        "Copy the input into a declared variable and set that variable in the Elsa 3 workflow before import. " +
                        RebuiltFunctionGuidance(callee.Name)), call, GlobalUse.Call);
                    VisitArguments(call);
                    return;
                }

                // Elsa 3 script outcomes convert to the returned completion form (spec 1208 FR-027).
                if (AllowsOutcomeSetters && callee.Name is "setOutcome" or "setOutcomes")
                {
                    RecordOutcomeSetter(call, callee.Name);
                    Edits.Add(new SourceEdit(callee.Start, callee.End, callee.Name == "setOutcome" ? "__elsa3SetOutcome" : "__elsa3SetOutcomes"));
                    foreach (var argument in call.Arguments)
                        Visit(argument);
                    return;
                }

                if (callee.Name == "toJson")
                {
                    ConvertToJson(call, callee);
                    return;
                }

                // Elsa 3's GUID and Base64 functions are Elsa 4 built-ins that return the same text (FR-006, FR-007, FR-026).
                if (Elsa3JavaScriptNames.Elsa4BuiltIns.Contains(callee.Name))
                {
                    // Elsa 3 registered built-ins and generated accessors in an order its source does not fix (R-3).
                    if (RefuseAmbiguousBuiltIn(callee.Name))
                    {
                        VisitArguments(call);
                        return;
                    }

                    foreach (var argument in call.Arguments)
                        Visit(argument);
                    return;
                }

                // String(d) of a date is its local text (FR-022).
                if (callee.Name == "String" && call.Arguments.Count == 1 && !IsDeclared("String"))
                {
                    Visit(call.Arguments[0]);
                    if (IsKnownDate(call.Arguments[0]))
                        ZoneDependent(call, DateUse.LocalFormat, null);
                    return;
                }

                // Date(...) without new returns the current time as local text (FR-022).
                if (callee.Name == "Date")
                {
                    foreach (var argument in call.Arguments)
                        Visit(argument);
                    ZoneDependent(call, DateUse.LocalFormat, null);
                    return;
                }

                if (RefusedHostFunctions.TryGetValue(callee.Name, out var refused))
                {
                    // A refusal a host function can take over is a missing global, reported with the components.
                    if (!CanBeMatched(callee.Name))
                        RefusedGlobalNames.Add(callee.Name);
                    // A refused Elsa 3 built-in a host function may take over says so (#5664); one it may not does not.
                    Report(CanBeMatched(callee.Name)
                        ? Elsa3ExpressionRewriteIssue.HostFunctionMissing(callee.Name, refused.Message, $"{refused.Guidance} {RebuiltFunctionGuidance(callee.Name)}")
                        : new Elsa3ExpressionRewriteIssue(Elsa3ImportDiagnosticCodes.ForbiddenCapability, refused.Message, refused.Guidance), call);
                    VisitArguments(call);
                    return;
                }

                if (!PureGlobalCalls.Contains(callee.Name))
                {
                    if (!CanBeMatched(callee.Name))
                        RefusedGlobalNames.Add(callee.Name);
                    var message = $"JavaScript calls '{callee.Name}', which an Elsa 4 script cannot call: it is not a function of the script itself, not an Elsa 4 built-in function and not a function registered on the Elsa 4 host.";
                    Report(CanBeMatched(callee.Name)
                        ? setterResolution?.Issue ?? Elsa3ExpressionRewriteIssue.HostFunctionMissing(callee.Name, message, UndeclaredFunctionGuidance(callee.Name))
                        : new Elsa3ExpressionRewriteIssue(Elsa3ImportDiagnosticCodes.ForbiddenCapability, message, UnmatchableFunctionGuidance), call);
                    VisitArguments(call);
                    return;
                }
            }

            if (node is Identifier used && !IsDeclared(used.Name) && !IsWriteTarget(used) && !IsTypeOfOperand(used))
            {
                // Annex B: Elsa 3 ran a block's function declaration as a function-wide variable too, Elsa 4 does not.
                if (IsBlockFunctionUse(used.Name))
                {
                    if (_reportedBlockFunctions.Add(used.Name))
                        Issues.Add(BlockFunctionUse(used.Name));
                    return;
                }

                // Elsa 3 exposed the CLR namespaces and importNamespace when CLR access was on: .NET usage, no component.
                if (ClrNamespaceRoots.Contains(used.Name))
                {
                    if (!_reportedClrNamespace)
                    {
                        _reportedClrNamespace = true;
                        Issues.Add(ClrNamespaceUsage());
                    }
                    return;
                }
            }

            if (node is NewExpression { Callee: Identifier { Name: "Date" } } construction && !IsDeclared("Date"))
            {
                VisitDateConstruction(construction);
                return;
            }

            if (node is NewExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Intl" }, Property: Identifier intlConstructor } } intlConstruction &&
                !IsDeclared("Intl") && IntlConstructors.Contains(intlConstructor.Name))
            {
                foreach (var argument in intlConstruction.Arguments)
                    Visit(argument);
                CheckIntlLocale(intlConstruction, intlConstructor.Name, intlConstruction.Arguments);
                return;
            }

            // Elsa 3's System.Guid: the calls whose Elsa 4 built-in gives the same value convert (#6311).
            if (node is CallExpression guidCall && TryConvertGuidCall(guidCall))
                return;

            if (node is CallExpression { Callee: MemberExpression dateOrLocaleCallee } dateOrLocaleCall &&
                VisitDateOrLocaleCall(dateOrLocaleCall, dateOrLocaleCallee))
                return;

            // A date turned into text implicitly ('at ' + d, `${d}`, String(d)) is local text in Elsa 3 (FR-022).
            if (node is BinaryExpression { Operator: Operator.Addition } addition)
            {
                Visit(addition.Left);
                Visit(addition.Right);
                if (IsKnownDate(addition.Left) || IsKnownDate(addition.Right))
                    ZoneDependent(addition, DateUse.LocalFormat, null);
                return;
            }

            if (node is AssignmentExpression { Left: Identifier assigned } assignmentToName)
            {
                Visit(assignmentToName.Right);
                Visit(assignmentToName.Left);
                // s += d joins the date's local text (FR-022). A reassigned name is never a date alias (see _dateAliases).
                if (assignmentToName.Operator == Operator.AdditionAssignment && IsKnownDate(assignmentToName.Right))
                    ZoneDependent(assignmentToName, DateUse.LocalFormat, null);
                return;
            }
            if (node is TemplateLiteral template)
            {
                foreach (var expression in template.Expressions)
                    Visit(expression);
                if (template.Expressions.Any(IsKnownDate))
                    ZoneDependent(template, DateUse.LocalFormat, null);
                return;
            }

            if (node is VariableDeclaration declaration)
            {
                foreach (var declarator in declaration.Declarations)
                {
                    Visit(declarator);
                    // An alias of a known date that is never assigned again is a known date (FR-022). Elsa 3 scripts mostly
                    // declare with var, so var counts as well as const and let.
                    if (declarator.Id is Identifier alias && declarator.Init is { } init && IsKnownDate(init) &&
                        DeclaringScope(alias.Name) is { } scope &&
                        !(_reassigned.TryGetValue(scope, out var reassigned) && reassigned.Contains(alias.Name)))
                    {
                        if (!_dateAliases.TryGetValue(scope, out var aliases))
                            _dateAliases[scope] = aliases = new HashSet<string>(StringComparer.Ordinal);
                        aliases.Add(alias.Name);
                    }
                }

                return;
            }

            // The arguments and a computed key are visited, so the custom globals they use are reported too (spec 1237 FR-016a).
            if (node is NewExpression { Callee: Identifier constructed } unavailableConstruction && IsUnavailableGlobal(constructed.Name))
            {
                Issues.Add(UnavailableGlobal(constructed.Name));
                foreach (var argument in unavailableConstruction.Arguments)
                    Visit(argument);
                return;
            }

            if (node is MemberExpression { Object: Identifier global } globalMember && IsUnavailableGlobal(global.Name) &&
                !IsNondeterministicMember(node))
            {
                Issues.Add(UnavailableGlobal(global.Name));
                if (globalMember.Computed)
                    Visit(globalMember.Property);
                return;
            }

            // A bare reference too, such as Date.now without a call or moment passed as a value.
            if (node is Identifier bareGlobal && IsUnavailableGlobal(bareGlobal.Name))
            {
                Issues.Add(UnavailableGlobal(bareGlobal.Name));
                return;
            }

            // A non-computed object key is a name, not a reference.
            if (node is MethodDefinition method)
            {
                if (method.Computed) Visit(method.Key);
                Visit(method.Value);
                return;
            }
            if (node is PropertyDefinition field)
            {
                if (field.Computed) Visit(field.Key);
                if (field.Value is not null) Visit(field.Value);
                return;
            }
            if (node is LabeledStatement label)
            {
                Visit(label.Body);
                return;
            }
            if (node is BreakStatement or ContinueStatement)
                return;
            if (node is Property { Computed: false, Shorthand: false } objectProperty)
            {
                Visit(objectProperty.Value);
                return;
            }

            // A reader passed around as a value has no static read to lower.
            if (node is Identifier reader && !IsDeclared(reader.Name) && !IsWriteTarget(reader) &&
                reader.Name != "variables" && IsWorkflowAccess(reader.Name))
            {
                RefuseHidden(reader.Name, GeneratedAccessorIssue(reader.Name) ?? DynamicIssue(
                    $"JavaScript uses '{reader.Name}' as a value (it stores it or passes it on) instead of calling it. The converter converts only a direct call of '{reader.Name}'."));
                return;
            }

            // new.target and import.meta name no binding: their identifiers are syntax, not references to a global.
            if (node is MetaProperty)
                return;

            // The converter rewrites only a direct call to a replaced global (#5664). Any other reference (an alias, a
            // callback, a stored function) names nothing in Elsa 4, so it is refused (#5691). A write to the name is
            // reported as an undeclared write instead.
            if (node is Identifier replacedValue && !IsDeclared(replacedValue.Name) &&
                !NeverMatchedGlobals.Contains(replacedValue.Name) && ReplacedGlobals.TryGetValue(replacedValue.Name, out var replacedBy) &&
                !IsWriteTarget(replacedValue))
            {
                if (_reportedReplacedReferences.Add(replacedValue.Name))
                {
                    Issues.Add(new Elsa3ExpressionRewriteIssue(
                        Elsa3ImportDiagnosticCodes.ReplacedFunctionReference,
                        $"JavaScript uses '{replacedValue.Name}' as a value instead of calling it; the converter rewrites only direct calls " +
                        $"to {string.Join(" or ", replacedBy.Select(name => $"'{name}'"))}.",
                        $"Call '{replacedValue.Name}' directly in the Elsa 3 script before import, for example " +
                        $"'items.map(item => {replacedValue.Name}(item))' instead of 'items.map({replacedValue.Name})'."));
                }
                return;
            }

            // Any other undeclared global read as a value (passed as a callback, aliased, read) is an Elsa 3 custom global
            // a host function could provide (spec 1237 FR-016a). Without one it names nothing in Elsa 4. A write to the name
            // is reported as an undeclared write instead.
            // A typeof operand is feature detection: Elsa 3 and Elsa 4 both evaluate it without a ReferenceError. A delete
            // operand is no read either (and is refused itself in strict mode).
            // The converter rewrites only a direct call, so the guidance for this use promises no rewrite.
            if (node is Identifier customGlobal && !IsDeclared(customGlobal.Name) && !IsWriteTarget(customGlobal) && !IsTypeOfOperand(customGlobal) &&
                !IsDeleteOperand(customGlobal) &&
                !TryGetAmbientKind(customGlobal.Name, out _) && !customGlobal.Name.Equals("args", StringComparison.Ordinal) &&
                !customGlobal.Name.Equals(Elsa4CompleteName, StringComparison.Ordinal) && CanBeMatched(customGlobal.Name))
            {
                // Every use is recorded, since its position decides whether it came before the script's own write; the report
                // keeps one per name. An object root or a new target gets the object guidance: no host function is an object.
                var objectMember = ObjectUse(customGlobal, out var isObject);
                var useGuidance = isObject ? ObjectUseGuidance(customGlobal.Name, objectMember) : ValueUseGuidance(customGlobal.Name);
                // A refused Elsa 3 built-in read as a value gets its own guidance, as its call does.
                AddMissingGlobal(RefusedHostFunctions.TryGetValue(customGlobal.Name, out var refusedValue)
                        ? Elsa3ExpressionRewriteIssue.HostFunctionMissing(
                            customGlobal.Name,
                            $"JavaScript uses the Elsa 3 built-in '{customGlobal.Name}' as a value, not in a direct call; Elsa 4 does not provide it.",
                            $"{refusedValue.Guidance} {useGuidance}")
                        : Elsa3ExpressionRewriteIssue.HostFunctionMissing(
                            customGlobal.Name,
                            $"JavaScript uses '{customGlobal.Name}', which nothing declares: the script has no variable, parameter or function of that name, and neither Elsa 4 nor a registered host function provides one.",
                            // A name nothing declares is nearly always a misspelt name or a text value without its quotes;
                            // a custom Elsa 3 global is the rare case, so it comes last.
                            UndeclaredNameGuidance(customGlobal.Name, NearestDeclared(customGlobal.Name)) + " (4) Only when '" + customGlobal.Name +
                            "' is a custom global the Elsa 3 host registered: " + useGuidance),
                    customGlobal, isObject ? GlobalUse.Object : GlobalUse.Value);
                return;
            }

            if (node is MemberExpression { Computed: false, Object: Identifier { Name: "args" }, Property: Identifier argumentName } argumentRead &&
                !IsDeclared("args"))
            {
                AddResolvedEdit(argumentRead, Elsa3AmbientReferenceKind.EvaluatorArgument, argumentName.Name);
                return;
            }

            if (node is Identifier { Name: "args" } && !IsDeclared("args"))
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                    "JavaScript reads 'args', the arguments Elsa 3 handed to an expression when it evaluated it. An Elsa 4 expression has no 'args'.",
                    "In Elsa 3, read the value from a variable or a workflow input instead, for example 'getVariable(\"AcmeOrder\")' or 'getInput(\"AcmeOrderId\")', and run the migration again."));
                return;
            }

            if (node is CallExpression { Callee: MemberExpression { Object: Identifier helperRoot, Property: Identifier helper } calledMember } nondeterministicCall &&
                IsNondeterministicCall(calledMember))
            {
                RefusedGlobalNames.Add(helperRoot.Name);
                Issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                    $"JavaScript calls '{helperRoot.Name}.{helper.Name}', which Elsa 3 did not provide.",
                    UniqueValueGuidance));
                VisitArguments(nondeterministicCall);
                return;
            }

            if (node is MemberExpression member && member.Object is Identifier root && !IsDeclared(root.Name) &&
                TryGetAmbientKind(root.Name, out var memberKind))
            {
                if (member.Computed && member.Property is Literal { Value: string literalMember })
                {
                    AddResolvedEdit(member, memberKind, literalMember);
                    return;
                }

                if (member.Computed || member.Property is not Identifier property)
                {
                    // Spec 1222 FR-027: variables[expr] keeps its form and is served by the run-time lookup.
                    if (member.Computed)
                    {
                        HasComputedVariableRead = true;
                        Visit(member.Property);
                        return;
                    }

                    Issues.Add(DynamicIssue($"JavaScript reads from '{root.Name}' without a fixed member name after it (as in '{root.Name}.AcmeOrder'), so the converter cannot tell which value is read."));
                    return;
                }

                AddResolvedEdit(member, memberKind, property.Name);
                return;
            }

            if (node is MemberExpression ordinaryMember)
            {
                Visit(ordinaryMember.Object);
                if (ordinaryMember.Computed)
                    Visit(ordinaryMember.Property);
                return;
            }

            if (node is Identifier bareIdentifier && !IsDeclared(bareIdentifier.Name) && TryGetAmbientKind(bareIdentifier.Name, out _))
            {
                // Spec 1222 FR-008, FR-027: the variables root used as a value (enumerated, passed, aliased) is an opaque
                // read the run-time lookup serves.
                HasComputedVariableRead = true;
                return;
            }

            foreach (var child in node.ChildNodes)
                Visit(child);
        }

        /// <summary>
        /// Elsa 3's <c>setVariable(name, value)</c>. In a Run JavaScript body a literal name of a declared variable becomes a
        /// whole assignment, <c>variables.name = value</c> (spec 1231 FR-032, Q6), and a computed name becomes
        /// <c>variables[name] = value</c> (FR-033 as amended). Refused with guidance (FR-033): an undeclared variable and an
        /// input expression (which only reads); in a reusable workflow, a write to one of its inputs (spec 1241).
        /// </summary>
        private void ConvertWorkflowState(CallExpression call, Identifier callee)
        {
            const string guidance = "In Elsa 3, do this in an activity instead, and run the migration again: a Correlate activity sets the correlation ID, a Set Name activity sets the instance name, and a Set Output activity sets an output. " +
                "In a workflow that is not a reusable one, the script of a Run JavaScript activity may also make the call itself, as a direct call with exactly these arguments: setOutput(name, value), setCorrelationId(value), setWorkflowInstanceName(value), getCorrelationId(), getWorkflowInstanceName(). " +
                "An expression on an activity's input only reads, and a script in a reusable workflow does not change the correlation ID, the instance name or the outputs.";
            if (!ConvertsWorkflowState)
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                    $"JavaScript calls '{callee.Name}' where the converter cannot convert it: in an expression on an activity's input, or in a script of a reusable workflow. It converts only in the script of a Run JavaScript activity of a workflow that is not reusable.", guidance));
                VisitArguments(call);
                return;
            }
            var getter = StateGetters.Contains(callee.Name);
            var count = getter ? 0 : callee.Name == "setOutput" ? 2 : 1;
            if (call.Arguments.Count != count || call.Arguments.Any(argument => argument is SpreadElement))
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(Elsa3ImportDiagnosticCodes.UnsupportedShape,
                    $"JavaScript calls '{callee.Name}' with another number of arguments than it takes, or with a spread argument ('...values').", guidance));
                VisitArguments(call);
                return;
            }
            if (!EnsureRootFree("workflowState", call))
            {
                VisitArguments(call);
                return;
            }
            if (RefuseAmbiguousBuiltIn(callee.Name))
            {
                return;
            }
            var target = callee.Name switch
            {
                "setWorkflowInstanceName" => "setInstanceName",
                "getWorkflowInstanceName" => "getInstanceName",
                _ => callee.Name
            };
            if (!getter && callee.Name != "setOutput")
            {
                var value = call.Arguments[0];
                if (value is Literal { Value: string literal } && string.IsNullOrWhiteSpace(literal))
                {
                    Issues.Add(new Elsa3ExpressionRewriteIssue(Elsa3ImportDiagnosticCodes.IdentityNormalization,
                        $"JavaScript calls '{callee.Name}' with an empty or blank text. Elsa 4 does not store a blank correlation ID or instance name as it is written, so the workflow would get another value than the script sets.",
                        "In Elsa 3, pass null to clear the value, or a text that is not blank, and run the migration again. Before: 'setCorrelationId(\"\")'. After: 'setCorrelationId(null)'. " +
                        "A value the script computes is checked when the workflow runs (VF-STATE-005)."));
                    VisitArguments(call);
                    return;
                }
                Edits.Add(new SourceEdit(value.Start, value.Start, "workflowState.requireExactIdentity(("));
                Edits.Add(new SourceEdit(value.End, value.End, "))"));
            }
            Edits.Add(new SourceEdit(callee.Start, callee.End, $"workflowState.{target}"));
            foreach (var argument in call.Arguments) Visit(argument);
        }

        private void ConvertSetVariable(CallExpression call)
        {
            if (!ConvertsVariableWrites)
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                    "JavaScript calls 'setVariable', which writes a workflow variable; an Elsa 4 input expression only reads.",
                    VariableWriteGuidance));
                VisitArguments(call);
                return;
            }

            if (call.Arguments.Count != 2 || call.Arguments.Any(argument => argument is SpreadElement))
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.UnsupportedShape,
                    "JavaScript calls 'setVariable' with other than a name and a value.",
                    "Call setVariable('name', value) with exactly a variable name and a value before import."));
                VisitArguments(call);
                return;
            }

            if (call.Arguments[0] is not Literal { Value: string name })
            {
                ConvertComputedSetVariable(call);
                return;
            }

            ConvertSetter(call, Elsa3AmbientReferenceKind.Variable, name, "setVariable", call.Arguments[1]);
        }

        /// <summary>
        /// <c>setVariable(k, v)</c> with a computed name becomes <c>variables[k] = v</c> (spec 1231 FR-033 as amended on
        /// 2026-11-20, #4899): the name resolves when the script runs, nearest scope first; a declared variable is written,
        /// and an undeclared name faults the step (FR-020a) where Elsa 3 created the variable. It is marked as a computed
        /// read too, so the conversion reports it as a script that reaches variables by computed names.
        /// </summary>
        private void ConvertComputedSetVariable(CallExpression call)
        {
            if (!EnsureRootFree(ExpressionParameterSurfaces.Variables, call))
            {
                VisitArguments(call);
                return;
            }

            HasComputedVariableRead = true;
            var name = call.Arguments[0];
            var value = call.Arguments[1];
            var standsAlone = _statementCalls.Contains(call);
            var grouped = value is SequenceExpression;
            Edits.Add(new SourceEdit(call.Start, name.Start, (standsAlone ? "" : "void (") + "variables["));
            Edits.Add(new SourceEdit(name.End, value.Start, "] = " + (grouped ? "(" : "")));
            Edits.Add(new SourceEdit(value.End, call.End, (grouped ? ")" : "") + (standsAlone ? "" : ")")));
            Visit(name);
            Visit(value);
        }

        /// <summary>
        /// Rewrites a setter call to a whole assignment through <c>variables</c>. A call that stands alone as a statement
        /// becomes <c>variables.x = v</c>; anywhere its value could be read (the trailing statement, which becomes the
        /// script's return, or inside an expression) it becomes <c>void (variables.x = v)</c>, since Elsa 3's setters
        /// returned nothing.
        /// </summary>
        private void ConvertSetter(CallExpression call, Elsa3AmbientReferenceKind kind, string name, string calleeName, Node value)
        {
            // A refused setter still has its value visited, so the custom globals it uses are reported (spec 1237 FR-016a).
            if (!TryConvertSetter(call, kind, name, calleeName, value))
                Visit(value);
        }

        private bool TryConvertSetter(CallExpression call, Elsa3AmbientReferenceKind kind, string name, string calleeName, Node value)
        {
            var resolution = resolve(new Elsa3AmbientReference(kind, name));
            // Spec 1241 FR-011: Elsa 3 held a reusable workflow's inputs as local variables a script could set; in Elsa 4
            // they are the activity's inputs, which a script reads and never writes. Whatever the call resolved to, a name
            // that is both a variable and an input is ambiguous (VF-IMP-002), for every write form.
            var target = resolution.Binding switch
            {
                VariableExpressionParameterBinding when resolution.VariableName is { } resolvedName => resolvedName,
                WorkflowRequestExpressionParameterBinding input => input.MemberKey,
                _ => name
            };
            if (NamesVariableAndInput(target))
            {
                Issues.Add(AmbiguousWithInput(calleeName, target));
                return false;
            }

            // The input itself: a generated setter that resolved to it, or a literal setVariable of a name that no variable
            // has but an input has.
            if (IsReusable && (resolution.Binding is WorkflowRequestExpressionParameterBinding ||
                               kind == Elsa3AmbientReferenceKind.Variable && resolution.Issue?.Code == Elsa3ImportDiagnosticCodes.DanglingReference &&
                               IsReusableInput(name)))
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                    $"JavaScript calls '{calleeName}', which writes '{name}', an input of this reusable workflow. Elsa 3 held a reusable workflow's inputs as local variables a script could set; " +
                    "in Elsa 4 they are the activity's inputs, which a script reads but never writes.",
                    $"Declare a variable in the Elsa 3 workflow, initialize it from input '{name}', and write that variable instead, before import."));
                return false;
            }

            if (!resolution.Succeeded)
            {
                Issues.Add(resolution.Issue switch
                {
                    // In a reusable workflow the write may have reached a variable of the workflow that uses it (#6321).
                    { Code: Elsa3ImportDiagnosticCodes.DanglingReference } missing when IsReusable =>
                        missing with { Code = Elsa3ImportDiagnosticCodes.SetterOfUndeclaredVariable },
                    { Code: Elsa3ImportDiagnosticCodes.DanglingReference } => new Elsa3ExpressionRewriteIssue(
                        Elsa3ImportDiagnosticCodes.SetterOfUndeclaredVariable,
                        $"JavaScript calls '{calleeName}' for variable '{name}', which the workflow does not declare. Elsa 3 created the variable on its first write; Elsa 4 never creates a variable from a script.",
                        $"Declare variable '{name}' in the Elsa 3 workflow before import."),
                    var issue => issue!
                });
                return false;
            }

            if (resolution.VariableName is not { } variableName || resolution.Binding is not VariableExpressionParameterBinding variable)
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                    $"JavaScript calls '{calleeName}', which writes '{name}', a value an Elsa 4 script cannot write (a workflow input or an activity result).",
                    "Copy the value into a declared variable and set that variable in the Elsa 3 workflow before import."));
                return false;
            }

            if (IsReadAsCopy(variable))
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                    $"JavaScript calls '{calleeName}' for '{name}', a loop's current value, which is read-only in Elsa 4.",
                    "Copy the loop's current value into another variable and set that variable in the Elsa 3 workflow before import."));
                return false;
            }

            if (!EnsureRootFree(ExpressionParameterSurfaces.Variables, call))
                return false;

            var pinned = new VariableExpressionParameterBinding(variable.DeclaringScopeNodeId, variable.VariableKey, ExpressionParameterSurfaces.Variables);
            if (!TryAddParameter(Parameters, ExpressionParameterSurfaces.VariablesKey(variableName), pinned, out var collision))
            {
                Issues.Add(collision!);
                return false;
            }

            var standsAlone = _statementCalls.Contains(call);
            // A comma expression is parenthesized in the source; it keeps its parentheses as the assigned value.
            var grouped = value is SequenceExpression;
            var prefix = (standsAlone ? "" : "void (") + FormatVariableAccess(variableName) + " = " + (grouped ? "(" : "");
            var suffix = (grouped ? ")" : "") + (standsAlone ? "" : ")");
            Edits.Add(new SourceEdit(call.Start, value.Start, prefix));
            Edits.Add(new SourceEdit(value.End, call.End, suffix));
            Visit(value);
            return true;
        }

        /// <summary>
        /// Whether an assignment target changes a member of a variable's value, read through <c>getVariable('name')</c>, a
        /// generated <c>get{Name}()</c> or <c>variables.name</c>, where that read becomes <c>variables.name</c> over the
        /// step's session (spec 1231 FR-032). A whole assignment of <c>variables.name</c>, a computed name, a loop's current
        /// value (read as a copy) and a workflow input are not.
        /// </summary>
        private bool IsVariableMemberTarget(Node target)
        {
            if (target is not MemberExpression)
                return false;

            Node current = target;
            while (current is MemberExpression member)
            {
                if (member.Object is Identifier { Name: "variables" } && !IsDeclared("variables"))
                {
                    if (ReferenceEquals(member, target))
                        return false;
                    var name = !member.Computed && member.Property is Identifier property ? property.Name
                        : member.Computed && member.Property is Literal { Value: string literal } ? literal
                        : null;
                    return name is not null && IsWritableMemberRoot(Elsa3AmbientReferenceKind.Variable, name);
                }

                current = member.Object;
            }

            if (current is not CallExpression { Callee: Identifier reader } read || IsDeclared(reader.Name))
                return false;
            if (reader.Name == "getVariable")
                return read.Arguments.Count == 1 && read.Arguments[0] is Literal { Value: string variable } &&
                       IsWritableMemberRoot(Elsa3AmbientReferenceKind.Variable, variable);
            if (read.Arguments.Count != 0 || !TryGetAccessorName(reader.Name, "get", out var accessor))
                return false;
            if (IsWritableMemberRoot(Elsa3AmbientReferenceKind.GeneratedAccessor, accessor))
                return true;
            if (_ambiguousMemberTarget is not null)
                return false;
            // A getter that resolved to an input whose name a variable shares (spec 1241).
            if (resolve(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedAccessor, accessor)) is
                    { Succeeded: true, Binding: WorkflowRequestExpressionParameterBinding getterInput } &&
                NamesVariableAndInput(getterInput.MemberKey))
            {
                _ambiguousMemberTarget = AmbiguousWithInput("a member change", getterInput.MemberKey);
                return false;
            }
            // In a reusable workflow, where Elsa 3 declared inputs as variables too, report a getter whose name is ambiguous as
            // that (VF-IMP-002) rather than as a change of an ambient value.
            if (IsReusable && resolve(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedAccessor, accessor)).Issue is
                    { Code: Elsa3ImportDiagnosticCodes.AmbiguousReference } ambiguousGetter)
                _ambiguousMemberTarget = ambiguousGetter;
            return false;
        }

        /// <summary>
        /// Whether <paramref name="name"/> names one or more of the reusable workflow's inputs, which Elsa 3 held as variables
        /// too (spec 1241). Names compare as the converter resolves variables and inputs: without regard to letter case.
        /// </summary>
        private bool IsReusableInput(string name) =>
            IsReusable && resolve(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.WorkflowRequest, name)) is
                { Succeeded: true } or { Issue.Code: Elsa3ImportDiagnosticCodes.AmbiguousReference };

        private static Elsa3ExpressionRewriteIssue AmbiguousWithInput(string calleeName, string name) => new(
            Elsa3ImportDiagnosticCodes.AmbiguousReference,
            $"JavaScript calls '{calleeName}' for '{name}', which names both a variable and an input of this reusable workflow; Elsa 3 declared the input as a variable too.",
            $"Rename the variable or the input '{name}' in the Elsa 3 workflow before import.");

        private bool IsWritableMemberRoot(Elsa3AmbientReferenceKind kind, string name)
        {
            if (resolve(new Elsa3AmbientReference(kind, name)) is not { Succeeded: true, VariableName: { } variableName, Binding: VariableExpressionParameterBinding variable } ||
                IsReadAsCopy(variable))
                return false;
            if (!NamesVariableAndInput(variableName))
                return true;
            _ambiguousMemberTarget = AmbiguousWithInput("a member change", variableName);
            return false;
        }

        /// <summary>
        /// Whether <paramref name="name"/> names both a variable and an input of the reusable workflow, which Elsa 3 declared
        /// as a variable too (spec 1241), compared as the converter resolves both: without regard to letter case.
        /// </summary>
        private bool NamesVariableAndInput(string name) =>
            IsReusableInput(name) && resolve(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.Variable, name)) is
                { Succeeded: true } or { Issue.Code: Elsa3ImportDiagnosticCodes.AmbiguousReference };

        private bool IsSessionVariable(Elsa3AmbientReferenceKind kind, string name) =>
            resolve(new Elsa3AmbientReference(kind, name)) is { Succeeded: true, VariableName: not null, Binding: VariableExpressionParameterBinding variable } &&
            !IsReadAsCopy(variable);

        /// <summary>
        /// Whether an input expression itself changes a value it read from a variable (#5894): a member assignment, update
        /// or delete, a changing array method, or Object.assign and its kin, through any local name or member. An opaque
        /// call is no change here. An analysis that fails reports no change: the run-time guard still applies.
        /// </summary>
        public bool InputChangesReadValue(Script script)
        {
            try
            {
                return new Elsa3ReusableVariableWriteAnalyzer(CachedScope, IsSessionVariable,
                    name => TryGetAccessorName(name, "get", out var accessor) ? accessor : null,
                    name => !NeverMatchedGlobals.Contains(name) && ReplacedGlobals.ContainsKey(name),
                    definiteWritesOnly: true).MayWrite(script);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                return false;
            }
        }

        /// <summary>
        /// Whether an input expression changes a value it read from a workflow input, by the same analysis as
        /// <see cref="InputChangesReadValue"/> with the inputs as the values to follow.
        /// </summary>
        public bool InputChangesWorkflowInput(Script script)
        {
            try
            {
                return new Elsa3ReusableVariableWriteAnalyzer(CachedScope,
                    (kind, name) => resolve(new Elsa3AmbientReference(kind, name)) is { Succeeded: true, Binding: WorkflowRequestExpressionParameterBinding },
                    name => TryGetAccessorName(name, "get", out var accessor) ? accessor : null,
                    name => !NeverMatchedGlobals.Contains(name) && ReplacedGlobals.ContainsKey(name),
                    definiteWritesOnly: true, namedReadsOnly: true).MayWrite(script);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                return false;
            }
        }

        public bool ReusableScriptMayWrite(Script script) =>
            new Elsa3ReusableVariableWriteAnalyzer(CachedScope, IsSessionVariable,
                name => TryGetAccessorName(name, "get", out var accessor) ? accessor : null,
                name => !NeverMatchedGlobals.Contains(name) && ReplacedGlobals.ContainsKey(name)).MayWrite(script);

        /// <summary>
        /// A Run JavaScript body reads a loop's item or index through args, as a copy: Elsa 4 freezes a loop value in a body
        /// (spec 1231 FR-006), and an Elsa 3 body that changed its item would fault where Elsa 3 ran.
        /// </summary>
        private bool IsReadAsCopy(VariableExpressionParameterBinding variable) =>
            Mode == Elsa3JavaScriptMode.Script &&
            !StringComparer.Ordinal.Equals(variable.DeclaringScopeNodeId, Elsa.Expressions.Core.Models.VariableReference.WorkflowScopeId) &&
            Elsa3.Mapping.ActivityMap.Rewrites.Elsa3LoopVariableReferencesRewrite.LoopVariableKeys.Contains(variable.VariableKey);

        /// <summary>
        /// The names a node writes as a plain binding: an assignment or destructuring target, an update, or the head of a
        /// <c>for…in</c>/<c>for…of</c> that declares nothing. Member targets are not names.
        /// </summary>
        private static IEnumerable<string> WrittenNames(Node node)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            switch (node)
            {
                case AssignmentExpression assignment:
                    CollectBindings(assignment.Left, names);
                    break;
                case UpdateExpression { Argument: Identifier updated }:
                    names.Add(updated.Name);
                    break;
                case ForInStatement { Left: not VariableDeclaration } forIn:
                    CollectBindings(forIn.Left, names);
                    break;
                case ForOfStatement { Left: not VariableDeclaration } forOf:
                    CollectBindings(forOf.Left, names);
                    break;
            }

            return names;
        }

        /// <summary>Whether the identifier being visited is the operand of delete, which reads no value.</summary>
        private bool IsDeleteOperand(Identifier identifier) =>
            _syntaxParents.Count >= 2 && _syntaxParents[^2] is UnaryExpression { Operator: Operator.Delete } unary && ReferenceEquals(unary.Argument, identifier);

        /// <summary>
        /// Whether the identifier being visited is used as an object: the root of a member access (<c>myLib.format(1)</c>)
        /// or a <c>new</c> target. Returns the member read, when it is a plain name. A function's own members
        /// (<c>name.call</c>, <c>name.apply</c>, <c>name.bind</c>) are a function use, not an object use.
        /// </summary>
        private string? ObjectUse(Identifier identifier, out bool isObject)
        {
            var parent = _syntaxParents.Count >= 2 ? _syntaxParents[^2] : null;
            switch (parent)
            {
                case MemberExpression member when ReferenceEquals(member.Object, identifier):
                    var name = member is { Computed: false, Property: Identifier property } ? property.Name : null;
                    isObject = name is not ("call" or "apply" or "bind");
                    return isObject ? name : null;
                case NewExpression construction when ReferenceEquals(construction.Callee, identifier):
                    isObject = true;
                    return null;
                default:
                    isObject = false;
                    return null;
            }
        }

        /// <summary>Whether the identifier being visited is the operand of typeof, which reads no binding of an undeclared name.</summary>
        private bool IsTypeOfOperand(Identifier identifier) =>
            _syntaxParents.Count >= 2 && _syntaxParents[^2] is UnaryExpression { Operator: Operator.TypeOf } unary && ReferenceEquals(unary.Argument, identifier);

        /// <summary>
        /// Whether the identifier being visited is a name an assignment, update or for-in/of loop writes, directly or
        /// through a destructuring target (<c>[x] = …</c>, <c>({ a: x } = …)</c>); <see cref="WrittenNames"/> reports those.
        /// </summary>
        private bool IsWriteTarget(Identifier identifier)
        {
            Node child = identifier;
            for (var index = _syntaxParents.Count - 2; index >= 0; index--)
            {
                switch (_syntaxParents[index])
                {
                    case Property property when ReferenceEquals(property.Value, child):
                    case ObjectPattern or ArrayPattern or RestElement:
                    case AssignmentPattern pattern when ReferenceEquals(pattern.Left, child):
                        child = _syntaxParents[index];
                        continue;
                    case AssignmentExpression assignment:
                        return ReferenceEquals(assignment.Left, child);
                    case UpdateExpression update:
                        return ReferenceEquals(update.Argument, child);
                    case ForInStatement forIn:
                        return ReferenceEquals(forIn.Left, child);
                    case ForOfStatement forOf:
                        return ReferenceEquals(forOf.Left, child);
                    default:
                        return false;
                }
            }
            return false;
        }

        private static Elsa3ExpressionRewriteIssue UndeclaredWrite(string name) => new(
            Elsa3ImportDiagnosticCodes.UnsupportedShape,
            $"JavaScript assigns to '{name}', which it never declares. Elsa 3 created a global; Elsa 4 runs in strict mode, where the assignment fails.",
            $"Declare it with let in the Elsa 3 workflow (let {name} = …;) before import. " +
            $"When '{name}' holds a value the script read from a variable and the script then changes that value ('{name}.status = …', '{name}.push(…)'), an input expression is refused for that as well, and only the next run can report it: " +
            $"give '{name}' a copy in the same edit ('let {name} = Object.assign({{}}, getAcmeOrder());' for an object, 'getAcmeLines().slice()' for a list) when nothing later relies on the change.");

        private void AddResolvedEdit(Node node, Elsa3AmbientReferenceKind kind, string name)
        {
            var resolution = resolve(new Elsa3AmbientReference(kind, name));
            if (!resolution.Succeeded)
            {
                Report(resolution.Issue!, node);
                return;
            }

            if (resolution is { WrappedResult: { } wrapped, VariableName: { } wrappedName, Binding: VariableExpressionParameterBinding wrappedVariable })
            {
                AddWrappedResultEdit(node, wrapped, wrappedName, wrappedVariable);
                return;
            }

            // Spec 1222 FR-026: a variable read becomes variables.<name>, spelled as the variable is declared, and is
            // pinned at publish to its nearest declaring scope. The parameter added here is what the converter resolved;
            // publish derives the pins again.
            // A RunJavaScript body reads a loop's item or index through args, as a copy (IsReadAsCopy).
            if (resolution.VariableName is { } variableName &&
                resolution.Binding is VariableExpressionParameterBinding variable &&
                !IsReadAsCopy(variable))
            {
                if (!EnsureRootFree(ExpressionParameterSurfaces.Variables, node))
                    return;

                var pinned = new VariableExpressionParameterBinding(variable.DeclaringScopeNodeId, variable.VariableKey, ExpressionParameterSurfaces.Variables);
                if (!TryAddParameter(Parameters, ExpressionParameterSurfaces.VariablesKey(variableName), pinned, out var variableCollision))
                {
                    Issues.Add(variableCollision!);
                    return;
                }

                Edits.Add(new SourceEdit(node.Start, node.End, ScriptValue(node, resolution.ScriptValueKind, "variables", variableName, FormatVariableAccess(variableName))));
                return;
            }

            // #3296: a lowered args.X inside a scope where the script declares its own args would read the script's
            // value, not the converted one.
            if (!EnsureRootFree("args", node))
                return;

            if (!TryAddParameter(Parameters, name, resolution.Binding!, out var collision))
            {
                Issues.Add(collision!);
                return;
            }

            Edits.Add(new SourceEdit(node.Start, node.End, ScriptValue(node, resolution.ScriptValueKind, "args", name, FormatArgumentAccess(name))));
        }

        /// <summary>
        /// Spec 1245 FR-010: a read of a variable an Elsa 3 ExecuteWorkflow captured its wrapped result into. The member
        /// read on it (dot, literal bracket or optional chaining) decides the Elsa 4 value: <c>.Output</c> is the variable,
        /// which holds the dispatch's Output; <c>.WorkflowInstanceId</c> and <c>.SubStatus</c> read the capturing node's
        /// <c>ChildWorkflowExecutionId</c> and <c>Status</c> outputs; <c>.Status</c> is "Finished", with the same frame and order checks;
        /// <c>.CorrelationId</c> and <c>.WorkflowDefinitionVersionId</c> are null; the whole value is rebuilt with Elsa 3's
        /// keys. A member is matched as Elsa 3's script engine matched it, ignoring the case of its first letter (#6465).
        /// Any other member is refused.
        /// </summary>
        private void AddWrappedResultEdit(Node node, Elsa3WrappedResultRead wrapped, string variableName, VariableExpressionParameterBinding variable)
        {
            var index = _syntaxParents.FindLastIndex(candidate => ReferenceEquals(candidate, node));
            var parent = index > 0 ? _syntaxParents[index - 1] : null;
            Node replaced = node;
            string? member = null;
            var hasMember = false;
            if (parent is MemberExpression read && ReferenceEquals(read.Object, node))
            {
                hasMember = true;
                member = read.Computed ? (read.Property as Literal)?.Value as string : (read.Property as Identifier)?.Name;
                replaced = read;
                if (member is null)
                {
                    Issues.Add(Elsa3WrappedResultReads.UnknownMember(variableName, null));
                    return;
                }

                // Elsa 3 read a result member whatever the case of its first letter (#6465): .output is .Output.
                member = Elsa3WrappedResultReads.Elsa3Member(member) ?? member;
            }

            string? text = member switch
            {
                "Status" => "(\"Finished\")",
                "CorrelationId" or "WorkflowDefinitionVersionId" => "(null)",
                _ => null
            };
            if (text is not null)
            {
                // "Finished" holds only once the node has run: a read before it, or in another frame, read V's earlier
                // value in Elsa 3, so it keeps the node-output rows' frame and order checks (spec 1245 FR-010).
                if (member == "Status" && wrapped.ProducerReadIssue is { } statusIssue)
                {
                    Issues.Add(statusIssue);
                    return;
                }
                Edits.Add(new SourceEdit(replaced.Start, replaced.End, text));
                return;
            }

            var usesOutput = !hasMember || member == "Output";
            var usesNode = !hasMember || member is "WorkflowInstanceId" or "SubStatus";
            if (!usesOutput && !usesNode)
            {
                Issues.Add(Elsa3WrappedResultReads.UnknownMember(variableName, member));
                return;
            }

            string? output = null;
            if (usesOutput)
            {
                if (!EnsureRootFree(ExpressionParameterSurfaces.Variables, node))
                    return;
                var pinned = new VariableExpressionParameterBinding(variable.DeclaringScopeNodeId, variable.VariableKey, ExpressionParameterSurfaces.Variables);
                if (!TryAddParameter(Parameters, ExpressionParameterSurfaces.VariablesKey(variableName), pinned, out var variableCollision))
                {
                    Issues.Add(variableCollision!);
                    return;
                }
                output = FormatVariableAccess(variableName);
            }

            string? instanceId = null;
            string? status = null;
            if (usesNode)
            {
                if (wrapped.ProducerReadIssue is { } issue)
                {
                    Issues.Add(issue);
                    return;
                }
                if (!EnsureRootFree("args", node))
                    return;
                if (!hasMember || member == "WorkflowInstanceId")
                    instanceId = AddNodeOutput(Elsa3WrappedResultReads.InstanceIdArgument(variableName), Elsa3WrappedResultReads.ChildWorkflowExecutionIdOutput);
                if (!hasMember || member == "SubStatus")
                    status = AddNodeOutput(Elsa3WrappedResultReads.StatusArgument(variableName), Elsa3WrappedResultReads.StatusOutput);
                if ((!hasMember || member == "WorkflowInstanceId") && instanceId is null || (!hasMember || member == "SubStatus") && status is null)
                    return;
            }

            text = member switch
            {
                null => Elsa3WrappedResultReads.WholeValue(output!, instanceId!, status!),
                "Output" => output!,
                "WorkflowInstanceId" => instanceId!,
                _ => Elsa3WrappedResultReads.SubStatus(status!)
            };
            Edits.Add(new SourceEdit(replaced.Start, replaced.End, text));

            string? AddNodeOutput(string argument, string outputKey)
            {
                var binding = new ActivityResultExpressionParameterBinding(wrapped.ProducerNodeId, outputKey);
                if (!TryAddParameter(Parameters, argument, binding, out var collision))
                {
                    Issues.Add(collision!);
                    return null;
                }
                return FormatArgumentAccess(argument);
            }
        }

        /// <summary>
        /// A converted read of a typed Elsa 3 value. A date-typed value, which Elsa 3 handed scripts as a <c>Date</c>,
        /// becomes a <c>Date</c> of the same instant, null kept (FR-032); a value that was a live .NET object is recorded
        /// for the .NET-usage analysis (FR-016).
        /// </summary>
        private string ScriptValue(Node node, Elsa3ScriptValueKind kind, string root, string name, string access)
        {
            switch (kind)
            {
                case Elsa3ScriptValueKind.Date:
                    _dateReads.Add(node);
                    return $"({access} == null ? {access} : new Date({access}))";
                case Elsa3ScriptValueKind.Guid:
                    KnownDotNetValues[$"{root}.{name}"] = JavaScriptDotNetValueKind.Guid;
                    break;
                case Elsa3ScriptValueKind.Object:
                    KnownDotNetValues[$"{root}.{name}"] = JavaScriptDotNetValueKind.Object;
                    break;
                case Elsa3ScriptValueKind.Collection:
                    KnownDotNetValues[$"{root}.{name}"] = JavaScriptDotNetValueKind.Collection;
                    break;
                case Elsa3ScriptValueKind.Dynamic:
                    WarnObjectAsText(node);
                    break;
                case Elsa3ScriptValueKind.File:
                    KnownDotNetValues[$"{root}.{name}"] = JavaScriptDotNetValueKind.File;
                    break;
            }

            return access;
        }

        /// <summary>
        /// #6676: warns, once per script, when the read being visited is turned into text and can be an object. The text of a
        /// JSON object or list was JSON in Elsa 3. An object kept in a local first is not followed.
        /// </summary>
        private void WarnObjectAsText(Node read)
        {
            if (!IsTurnedIntoText(read) || Warnings.Any(warning => warning.Code == Elsa3ImportDiagnosticCodes.ObjectAsText))
                return;
            Warnings.Add(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.ObjectAsText,
                $"JavaScript turns a value into text at {Position(read)}, and the value's type does not rule out an object or a list. The text of an object that was read as JSON was indented JSON in Elsa 3; in Elsa 4 it is '[object Object]', and the text of a list is its items with commas between them.",
                "No action is needed when the value is always text, a number or true/false. When it can be an object or a list, write the text you need in Elsa 3 and run the migration again: " +
                "read a member of it, for example 'getAcmeOrder().total', or use 'JSON.stringify(getAcmeOrder())'."));
        }

        private bool IsTurnedIntoText(Node read)
        {
            var parent = _syntaxParents.Count >= 2 ? _syntaxParents[^2] : null;
            return parent switch
            {
                // A tagged template hands its values to the tag function as they are.
                TemplateLiteral => _syntaxParents.Count < 3 || _syntaxParents[^3] is not TaggedTemplateExpression,
                BinaryExpression { Operator: Operator.Addition } => IsTextSum(_syntaxParents.Take(_syntaxParents.Count - 1).Reverse()
                    .TakeWhile(node => node is BinaryExpression { Operator: Operator.Addition }).Last()),
                AssignmentExpression { Operator: Operator.AdditionAssignment } assignment => ReferenceEquals(assignment.Right, read),
                CallExpression { Callee: Identifier { Name: "String" } } call => !ReferenceEquals(call.Callee, read) && !IsDeclared("String"),
                // The receiver of toString() is visited straight from its call.
                CallExpression { Callee: MemberExpression callee } => ReferenceEquals(callee.Object, read) && FixedKey(callee) == "toString",
                _ => false
            };

            static bool IsTextSum(Node node) => node switch
            {
                BinaryExpression { Operator: Operator.Addition } sum => IsTextSum(sum.Left) || IsTextSum(sum.Right),
                Literal { Value: string } or TemplateLiteral => true,
                _ => false
            };
        }

        /// <summary>
        /// Refuses a converted read whose Elsa 4 root the script declares itself in an enclosing scope (#3296,
        /// faithful-or-refuse, spec 1222 FR-028): the read would bind to the script's own value.
        /// </summary>
        private bool EnsureRootFree(string root, Node read)
        {
            if (!IsDeclared(root))
                return true;

            Issues.Add(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.AmbiguousReference,
                $"JavaScript declares its own '{root}', and a converted read in its scope would become '{root}' too, reading the script's value instead of the workflow's.",
                $"Rename the script's '{root}' in the Elsa 3 workflow before import."));
            return false;
        }

        private static string FormatVariableAccess(string name) =>
            IsJavaScriptIdentifier(name)
                ? $"variables.{name}"
                : $"variables[{JsonSerializer.Serialize(name)}]";

        private static string FormatArgumentAccess(string name) =>
            IsJavaScriptIdentifier(name)
                ? $"args.{name}"
                : $"args[{JsonSerializer.Serialize(name)}]";

        private static bool IsJavaScriptIdentifier(string value) =>
            value.Length > 0 && (char.IsLetter(value[0]) || value[0] is '_' or '$') &&
            value.Skip(1).All(character => char.IsLetterOrDigit(character) || character is '_' or '$');

        /// <summary>
        /// The ambient object roots Elsa 3 JavaScript has: only <c>variables</c>. Elsa 3 has no <c>input</c> or
        /// <c>output</c> object, so those names are ordinary script locals.
        /// </summary>
        private static bool TryGetAmbientKind(string root, out Elsa3AmbientReferenceKind kind)
        {
            kind = Elsa3AmbientReferenceKind.Variable;
            return root.Equals("variables", StringComparison.Ordinal);
        }

        /// <summary>
        /// Whether an assignment or update target changes an ambient value (#6222): its object chain alone decides, that is
        /// the root of a member chain and each target of a destructuring pattern. A computed key, a destructuring default
        /// and a reader's arguments only read; the visit checks them as reads, so a change inside a key is still refused
        /// (<c>result[getOrder().count++] = 1</c>). Any other object (a call, a conditional, a sequence) may hand back an
        /// ambient value, so it keeps the whole walk.
        /// </summary>
        /// <summary>
        /// A change of a value the workflow handed the script (a variable, a workflow input, a loop's current value),
        /// by an assignment to it or to a member of its value. The finding names the value, says what Elsa 3 did with
        /// the change, and gives the change to make in Elsa 3 for a variable and for a read-only value.
        /// </summary>
        private Elsa3ExpressionRewriteIssue AmbientValueChange(string what) => new(
            Elsa3ImportDiagnosticCodes.ForbiddenCapability,
            $"JavaScript changes {what} in place: it assigns to the value or to a member of it. In Elsa 3 the workflow kept a change to an object, so everything that read the value afterwards saw it; a list was handed to the script as a copy on every read, so a change to a list was lost when the script ended. " +
            "In Elsa 4 a script cannot change a value it was handed: a variable changes only through a Set Variable activity or, in a Run JavaScript activity, setVariable; " +
            "a workflow input and a loop's current value never change.",
            $"In Elsa 3, change the script so that it no longer changes {what} in place, and run the migration again. " +
            (Mode == Elsa3JavaScriptMode.Script
                ? "When it is a variable: write the whole new value with setVariable('AcmeOrder', value), or change a member through getVariable, as in 'getVariable(\"AcmeOrder\").status = \"Paid\";'. "
                : "When it is a variable: move the change into a Set Variable activity, or into a Run JavaScript activity (its script sets a variable with setVariable('AcmeOrder', value)), placed before this activity; an expression on an activity's input cannot set variables. ") +
            "When it is a workflow input or a loop's current value: it is read-only, so work on a copy. Add a variable (for example 'AcmeOrderWork', type Object), store the changed copy in it, and point every later reader of the changed value at that variable. " +
            "Before: 'getInput(\"AcmeOrder\").status = \"Paid\";' in a Run JavaScript activity, and a later activity reads 'getInput(\"AcmeOrder\").status'. " +
            "After: 'setVariable(\"AcmeOrderWork\", { ...getInput(\"AcmeOrder\"), status: \"Paid\" });', and the later activity reads 'getAcmeOrderWork().status'. " +
            "When only this script needs the changed value, a local copy is enough: 'const order = { ...getInput(\"AcmeOrder\") }; order.status = \"Paid\";' ('...' copies one level only). " +
            "When the change reaches a nested member, do not put a second '...' inside the first: the conversion does not follow that form, and for a workflow input it refuses it with ELS3-INPUT-CHANGES-VARIABLE. " +
            "Copy the whole value: 'const order = JSON.parse(JSON.stringify(getInput(\"AcmeOrder\"))); order.customer.name = \"Acme\";'. " +
            ListChangeRule + " " +
            "Check, for an object, every expression that reads the value after this script: in Elsa 3 it saw the change, so each must read the variable that now holds the changed copy.");

        /// <summary>How a refusal names the handed value a change target reaches: the reader call or the name, as the script writes it.</summary>
        private string? AmbientRootText(Node node)
        {
            if (node is MemberExpression { Computed: false, Object: Identifier owner, Property: Identifier member } && ContainsAmbientRoot(owner))
                return $"'{owner.Name}.{member.Name}'";
            if (node is Identifier identifier && ContainsAmbientRoot(identifier))
                return $"'{identifier.Name}'";
            if (node is CallExpression { Callee: Identifier reader } call && IsAmbientReader(call))
            {
                var named = call.Arguments is [Literal { Value: string name }] ? name : null;
                return reader.Name switch
                {
                    "getInput" when named is not null => $"workflow input '{named}'",
                    "getVariable" when named is not null => $"variable '{named}'",
                    "getInput" or "getVariable" => $"the value '{reader.Name}(...)' returns",
                    _ => $"the value '{reader.Name}()' returns (the variable or workflow input of that name)",
                };
            }

            foreach (var child in node.ChildNodes)
            {
                if (AmbientRootText(child) is { } found)
                    return found;
            }

            return null;
        }

        private bool TargetReachesAmbientRoot(Node target) => target switch
        {
            MemberExpression member => TargetReachesAmbientRoot(member.Object),
            ChainExpression chain => TargetReachesAmbientRoot(chain.Expression),
            ArrayPattern or ObjectPattern or RestElement => target.ChildNodes.Any(TargetReachesAmbientRoot),
            Property property => TargetReachesAmbientRoot(property.Value),
            AssignmentPattern assigned => TargetReachesAmbientRoot(assigned.Left),
            _ => ContainsAmbientRoot(target),
        };

        /// <summary>
        /// The workflow instance built-in (<c>getCorrelationId</c>, …) a change of <paramref name="target"/> goes through
        /// (#6230), and whether the change reaches it through a member rather than changing the call itself; or null. It follows the object chain and destructuring targets like
        /// <see cref="TargetReachesAmbientRoot"/>, so a computed key that reads one stays a read; unlike it, an object it
        /// does not follow is searched only where its value can come from, never as a whole. Like the ambient roots, a value
        /// held elsewhere first (a local, a literal's element, a call's result) is not tracked.
        /// </summary>
        private (string Reader, bool ThroughMember)? InstanceReaderOf(Node target) => target switch
        {
            MemberExpression member => InstanceReaderOf(member.Object) is { } reached ? reached with { ThroughMember = true } : null,
            ChainExpression chain => InstanceReaderOf(chain.Expression),
            ArrayPattern or ObjectPattern or RestElement => target.ChildNodes.Select(InstanceReaderOf).FirstOrDefault(reached => reached is not null),
            Property property => InstanceReaderOf(property.Value),
            AssignmentPattern assigned => InstanceReaderOf(assigned.Left),
            // An object the converter does not follow is checked where its value can come from: either branch of a
            // conditional, either side of a logical expression, a sequence's last expression, an awaited value and the
            // value of an assignment that hands it back (=, ||=, &&=, ??=; += and the like make a new value). A
            // conditional's test, a literal's elements and another call's arguments only read.
            ConditionalExpression conditional => InstanceReaderOf(conditional.Consequent) ?? InstanceReaderOf(conditional.Alternate),
            LogicalExpression logical => InstanceReaderOf(logical.Left) ?? InstanceReaderOf(logical.Right),
            SequenceExpression sequence => InstanceReaderOf(sequence.Expressions[^1]),
            AwaitExpression awaited => InstanceReaderOf(awaited.Argument),
            AssignmentExpression
            {
                Operator: Operator.Assignment or Operator.LogicalOrAssignment or Operator.LogicalAndAssignment or Operator.NullishCoalescingAssignment,
            } assignment => InstanceReaderOf(assignment.Right),
            CallExpression call when IsInstanceReader(call) => (((Identifier)call.Callee).Name, false),
            _ => null,
        };

        /// <summary>
        /// Whether <paramref name="call"/> reads workflow instance metadata through an Elsa 3 built-in the conversion keeps:
        /// <c>getCorrelationId</c> and <c>getWorkflowInstanceId</c> (read as <c>args.workflowCorrelationId</c> and
        /// <c>args.workflowInstanceId</c>), and in a non-reusable Run JavaScript body the <c>workflowState</c> getters, which take over
        /// <c>getCorrelationId</c> there (<c>workflowState.getCorrelationId()</c>). Scripts only read the value, so a
        /// change through it is refused (#6230). A built-in whose name a variable's or input's generated getter shares is
        /// ambiguous, and a function the script declares in a block is its own; both stay reported as such.
        /// </summary>
        private bool IsInstanceReader(CallExpression call) =>
            call.Callee is Identifier reader && !IsDeclared(reader.Name) && !IsBlockFunctionUse(reader.Name) &&
            (InstanceMembers.ContainsKey(reader.Name) || ConvertsWorkflowState && StateGetters.Contains(reader.Name)) &&
            !resolve(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedAccessor, reader.Name["get".Length..])).Succeeded;

        /// <summary>
        /// The refusal of a change through the value <paramref name="reader"/> returns (text or null): a change of a member
        /// reached through it (possibly, where the value comes through a branch), or a change of the value itself (an
        /// assignment or update of the call), which failed in Elsa 3. Neither is reproduced.
        /// </summary>
        private Elsa3ExpressionRewriteIssue InstanceValueChange(string reader, bool changesMember) => changesMember
            ? new(
                Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                $"JavaScript may change a member reached through the value '{reader}()' returns. That value is the workflow instance's " +
                (reader == "getWorkflowInstanceId" ? "text" : "text (or null)") +
                ", which scripts only read; the conversion refuses the change rather than guess what it did in Elsa 3.",
                "Remove the change, or keep the member on a local object of the script's own, in the Elsa 3 workflow before import.")
            : new(
                Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                $"JavaScript changes the value '{reader}()' returns itself. Elsa 3 failed on that change, and the conversion does not reproduce it.",
                $"Copy the value into a local first (let value = {reader}();) and change the local{InstanceChangeRoute(reader)}, " +
                "in the Elsa 3 workflow before import.");

        /// <summary>
        /// The setter that changes the instance value <paramref name="reader"/> reads, where the script can call one: in a
        /// non-reusable Run JavaScript body. Elsewhere an activity would, which this script cannot tell exists there.
        /// </summary>
        private string InstanceChangeRoute(string reader) => reader switch
        {
            "getCorrelationId" when ConvertsWorkflowState => "; to change the instance's correlation ID, call setCorrelationId(value)",
            "getWorkflowInstanceName" => "; to change the instance's name, call setWorkflowInstanceName(value)",
            _ => string.Empty,
        };

        /// <summary>
        /// Whether a mutation target reaches an ambient value: the <c>variables</c> or <c>args</c> root, or a value read
        /// through <c>getVariable</c>/<c>getInput</c> or a generated getter (Elsa 4 hands expressions frozen values). A
        /// workflow instance built-in has its own refusal (<see cref="InstanceReaderOf"/>).
        /// </summary>
        private bool ContainsAmbientRoot(Node node)
        {
            if (node is Identifier identifier && !IsDeclared(identifier.Name) &&
                (TryGetAmbientKind(identifier.Name, out _) || identifier.Name.Equals("args", StringComparison.Ordinal)))
                return true;
            if (node is CallExpression call && IsAmbientReader(call))
                return true;
            foreach (var child in node.ChildNodes)
            {
                if (ContainsAmbientRoot(child))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Whether <paramref name="call"/> reads an ambient value: <c>getVariable</c>, <c>getInput</c>, or a
        /// <c>get{Name}()</c> getter Elsa 3 generated for a variable or input. A <c>get{Name}()</c> that names no variable
        /// or input is no ambient read: it is the undeclared custom global it was (spec 1237 FR-016a), reported as such,
        /// so a change of a member of its result is no change of an ambient value.
        /// </summary>
        private bool IsAmbientReader(CallExpression call) =>
            call.Callee is Identifier reader && !IsDeclared(reader.Name) &&
            (reader.Name is "getVariable" or "getInput" ||
             TryGetAccessorName(reader.Name, "get", out var accessor) &&
             !resolve(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedAccessor, accessor)).NoSource);

        /// <summary>
        /// Whether Elsa 3 generated an accessor under <paramref name="name"/>, resolvable or not: a getter for a variable,
        /// input or activity output, a setter for a variable only (and, in a reusable run, an input Elsa 3 declared as a
        /// variable; spec 247 R-2).
        /// </summary>
        private bool ClashesWithGeneratedAccessor(string name) =>
            HasAccessorShape(name, "get", out var getter)
                ? !resolve(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedAccessor, getter)).NoSource
                : HasAccessorShape(name, "set", out var setter) &&
                  !resolve(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedSetter, setter)).NoSource;

        /// <summary>
        /// Refuses a call of an Elsa 3 built-in when the workflow also gave Elsa 3 an accessor of that name: Elsa 3 registered
        /// the two in an order its source does not fix (spec 247 R-3).
        /// </summary>
        private bool RefuseAmbiguousBuiltIn(string name)
        {
            if (!ClashesWithGeneratedAccessor(name))
                return false;
            Issues.Add(GeneratedAccessorIssue(name) ?? new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.AmbiguousReference,
                $"JavaScript calls '{name}', which has two meanings in this workflow: an Elsa 3 built-in function, and the function Elsa 3 generated to read the variable or input named '{name[3..]}'. The export does not show which of the two the script got.",
                $"In Elsa 3, give the variable or input '{name[3..]}' another name, use the new name in the scripts that read it, and run the migration again. '{name}()' then means the built-in function only."));
            return true;
        }

        /// <summary>Why the accessor Elsa 3 generated under <paramref name="name"/> does not convert at all; null when a direct call of it does.</summary>
        private Elsa3ExpressionRewriteIssue? GeneratedAccessorIssue(string name) =>
            HasAccessorShape(name, "get", out var getter) && resolve(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedAccessor, getter)) is { NoSource: false } resolution
                ? resolution.Issue
                : null;

        /// <summary>
        /// Whether registering a host function with <paramref name="name"/> as its member name would convert a call to it, so
        /// a refusal may name that route (#5664).
        /// </summary>
        private bool CanBeMatched(string name) => !NeverMatchedGlobals.Contains(name) && !ClashesWithGeneratedAccessor(name);

        /// <summary>
        /// Whether <paramref name="name"/> has the shape of an Elsa 3 generated accessor (<c>get{Name}</c> or
        /// <c>set{Name}</c>), built-in or not, and the <c>{Name}</c> part as written.
        /// </summary>
        private static bool HasAccessorShape(string name, string prefix, out string accessor)
        {
            accessor = name.Length > prefix.Length ? name[prefix.Length..] : string.Empty;
            return accessor.Length > 0 && name.StartsWith(prefix, StringComparison.Ordinal);
        }

        /// <summary>
        /// Whether <paramref name="name"/> has the shape of an Elsa 3 generated accessor (<c>get{Name}</c> or
        /// <c>set{Name}</c>) rather than a built-in, and the <c>{Name}</c> part as written.
        /// </summary>
        private static bool TryGetAccessorName(string name, string prefix, out string accessor)
        {
            accessor = name.Length > prefix.Length ? name[prefix.Length..] : string.Empty;
            return accessor.Length > 0 && name.StartsWith(prefix, StringComparison.Ordinal) &&
                   !Elsa3JavaScriptNames.BuiltIns.Contains(name);
        }

        /// <summary>
        /// Rewrites a call to an Elsa 3 global into a call to the host function with that member name
        /// (<c>getSettings()</c> becomes <c>acme.getSettings()</c>). The arguments convert as written.
        /// </summary>
        /// <summary>The name a generated accessor stands for: <c>getOrder</c> and <c>setOrder</c> name <c>Order</c>.</summary>
        private static string AccessorSubject(string accessor) =>
            accessor.Length > 3 && (accessor.StartsWith("get", StringComparison.Ordinal) || accessor.StartsWith("set", StringComparison.Ordinal)) ? accessor[3..] : accessor;

        private void ConvertReplacedGlobal(CallExpression call, Identifier callee, string[] replacements)
        {
            if (replacements.Length > 1)
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.AmbiguousReference,
                    $"JavaScript calls '{callee.Name}', which more than one registered host function carries as its name: {string.Join(", ", replacements.Select(name => $"'{name}'"))}.",
                    $"Register '{callee.Name}' under one namespace only, or rename the other functions, before import."));
                VisitArguments(call);
                return;
            }

            // Elsa 3 registered custom functions and generated accessors in an order its source does not fix (R-3): any
            // accessor Elsa 3 generated under the name, resolvable or not (two variables, an activity output), clashes.
            // A matched Elsa 3 built-in (getConfig, getLastResult, …) clashes with an accessor too: Elsa 3 generated one for a
            // variable named Config whatever the built-in was called.
            if (ClashesWithGeneratedAccessor(callee.Name))
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.AmbiguousReference,
                    $"JavaScript calls '{callee.Name}', which has two meanings: a function the conversion replaces with an Elsa 4 host function (an Elsa 3 built-in or a custom function of the host), " +
                    $"and the accessor Elsa 3 generated for the variable, input or activity output named '{AccessorSubject(callee.Name)}'. " +
                    "In Elsa 3 the name had one meaning when the script ran, and the Elsa 3 host application decided which, not the workflow: Elsa 3 sets the functions of a script in order and the last one set keeps the name. " +
                    "The accessor is set by Elsa 3's own JavaScript handlers. It replaces a function the host adds through the JavaScript engine options (JintOptions.ConfigureEngine) and a function set by a handler of the host registered before Elsa's, which is every handler registered before or inside the AddElsa call. " +
                    "Only a function set by a handler registered after Elsa's (after the AddElsa call, or by a feature applied after the JavaScript feature) replaces the accessor. When the host sets JintOptions.DisableWrappers, Elsa 3 generated no accessors and used the custom function. The conversion reads the export, not the host, so it does not choose.",
                    $"Which meaning Elsa 3 used is the same for every workflow of one host, so decide it once: in the Elsa 3 host's source, find where the function '{callee.Name}' is set (engine.SetValue(\"{callee.Name}\", ...)). " +
                    "That call sits in a JintOptions.ConfigureEngine callback or in a class that handles the EvaluatingJavaScript notification; for a handler, also find where the class is registered (AddNotificationHandler, AddNotificationHandlersFrom or a feature) and whether that is before, inside or after the AddElsa call. " +
                    "Set through JintOptions.ConfigureEngine, or in a notification handler for EvaluatingJavaScript registered before or inside the AddElsa call: Elsa 3 used the variable. In a handler registered after the AddElsa call, or by a feature that depends on the JavaScript feature, or in a host that sets JintOptions.DisableWrappers: Elsa 3 used the custom function. " +
                    "Without the host's source, the workflow itself often tells, provided it works in Elsa 3 today: the meaning Elsa 3 used is the one the script's use fits. " +
                    $"When the script reads members of the result or passes arguments that only the custom function's result has (and the variable '{AccessorSubject(callee.Name)}' is never set, or holds something else), Elsa 3 used the function; when the use fits only what the workflow stores in the variable, it used the variable. " +
                    $"When that does not settle it: in Elsa 3, run a workflow in which a Set Variable gives '{AccessorSubject(callee.Name)}' a value you will recognise (for example 'acme-check') and a Run JavaScript activity then returns '{callee.Name}()'; the result is 'acme-check' when Elsa 3 used the variable. " +
                    $"Then, in Elsa 3, give the variable, input or activity output another name (for example '{AccessorSubject(callee.Name)}Value'), so that the two no longer share a name, and run the migration again. " +
                    $"When Elsa 3 used the variable: rename every read and write of it in every script of the workflow with it, '{callee.Name}()' to 'get{AccessorSubject(callee.Name)}Value()', the matching set call, and reads by name such as getVariable('{AccessorSubject(callee.Name)}') or Liquid 'Variables.{AccessorSubject(callee.Name)}'. " +
                    $"When Elsa 3 used the custom function: leave the '{callee.Name}()' calls as they are; they then convert to the host function. " +
                    "No one change is right in both cases (renaming the calls is wrong when the function was used, and leaving them is wrong when the variable was), so settle which it was first. " +
                    "Before: variable 'AcmeRegion' and a custom function 'getAcmeRegion'; a script returns 'getAcmeRegion()'. After, when Elsa 3 used the variable: variable 'AcmeRegionValue', and the script returns 'getAcmeRegionValue()'. " +
                    $"Check: search the workflow for '{AccessorSubject(callee.Name)}' afterwards; a call that was missed keeps this finding or changes meaning."));
                VisitArguments(call);
                return;
            }

            var replacement = replacements[0];
            var root = replacement[..replacement.IndexOf('.', StringComparison.Ordinal)];
            if (IsDeclared(root))
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.AmbiguousReference,
                    $"JavaScript declares its own '{root}', and the converter turns '{callee.Name}' into '{replacement}'.",
                    $"Rename the script's '{root}' in the Elsa 3 workflow before import."));
                VisitArguments(call);
                return;
            }

            Edits.Add(new SourceEdit(callee.Start, callee.End, replacement));
            foreach (var argument in call.Arguments)
                Visit(argument);
        }

        /// <summary>
        /// Elsa 3's <c>toJson(x)</c> becomes <c>JSON.stringify(x)</c>, with a behaviour warning naming the text
        /// differences (spec 1223 FR-009). Elsa 4 has no <c>toJson</c>.
        /// </summary>
        private void ConvertToJson(CallExpression call, Identifier callee)
        {
            if (call.Arguments.Count != 1 || call.Arguments[0] is SpreadElement)
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                    $"JavaScript calls 'toJson' with other than one argument at {Position(call)}.",
                    "Call it with exactly one argument before import."));
                VisitArguments(call);
                return;
            }

            if (IsDeclared("JSON"))
            {
                Issues.Add(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.AmbiguousReference,
                    "JavaScript declares its own 'JSON', and the converter turns Elsa 3's 'toJson' into 'JSON.stringify'.",
                    "Rename the script's 'JSON' in the Elsa 3 workflow before import."));
                VisitArguments(call);
                return;
            }

            Visit(call.Arguments[0]);
            Edits.Add(new SourceEdit(callee.Start, callee.End, "JSON.stringify"));
            Warnings.Add(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.ToJsonRewritten,
                $"JavaScript calls 'toJson' at {Position(call)}, converted to JSON.stringify. The text can differ from Elsa 3's: Elsa 3 wrote the HTML-sensitive characters <, >, &, ', + and ` and characters outside the Basic Multilingual Plane as \\uXXXX escapes, wrote a Date with trimmed fractional seconds, wrote undefined as null and failed on NaN; JSON.stringify omits an undefined property and writes NaN as null. The parsed value is the same apart from the undefined and NaN cases.",
                "Check that nothing depends on the exact text, before import."));
        }

        private enum DateUse
        {
            /// <summary>A local getter or setter (<c>getHours()</c>, <c>setDate()</c>).</summary>
            LocalField,

            /// <summary>The local multi-argument constructor (<c>new Date(2026, 9, 28)</c>).</summary>
            LocalConstructor,

            /// <summary>A parse of text without an offset, or of a value that is not a literal.</summary>
            Parse,

            /// <summary>Local text: <c>toString()</c>, <c>toDateString()</c>, <c>toTimeString()</c>, <c>Date()</c>.</summary>
            LocalFormat,

            /// <summary>Locale text formatted in the server's zone: a locale but no <c>timeZone</c>.</summary>
            ZoneFormat,
        }

        /// <summary>Methods that exist only on <c>Date</c> and read or write local time (FR-022), recognised by name.</summary>
        private static readonly HashSet<string> LocalDateMethods = new(StringComparer.Ordinal)
        {
            "getDate", "getDay", "getFullYear", "getHours", "getMilliseconds", "getMinutes", "getMonth", "getSeconds",
            "getTimezoneOffset", "getYear", "setDate", "setFullYear", "setHours", "setMilliseconds", "setMinutes",
            "setMonth", "setSeconds", "setYear", "toDateString", "toTimeString",
        };

        private static readonly HashSet<string> LocaleMethods = new(StringComparer.Ordinal)
        {
            "toLocaleString", "toLocaleDateString", "toLocaleTimeString",
        };

        private static readonly HashSet<string> IntlConstructors = new(StringComparer.Ordinal)
        {
            "DateTimeFormat", "NumberFormat", "Collator", "PluralRules", "RelativeTimeFormat", "ListFormat", "DisplayNames",
            "Segmenter",
        };

        /// <summary>
        /// Date statics, local date methods and locale-dependent calls (FR-021 to FR-024, FR-033). Returns false for any
        /// other member call, which the caller visits as usual.
        /// </summary>
        private bool VisitDateOrLocaleCall(CallExpression call, MemberExpression callee)
        {
            if (callee.Computed || callee.Property is not Identifier property)
                return false;
            var name = property.Name;
            var receiver = callee.Object;

            if (receiver is Identifier { Name: "Date" } && !IsDeclared("Date"))
            {
                if (name != "parse")
                    return false;
                foreach (var argument in call.Arguments)
                    Visit(argument);
                if (call.Arguments.Count > 0 && !IsZoneIndependentText(call.Arguments[0]))
                    ZoneDependent(call, DateUse.Parse, () => Edits.Add(new SourceEdit(callee.Start, callee.End, $"{Helper()}.parse")));
                return true;
            }

            if (receiver is Identifier { Name: "Intl" } && !IsDeclared("Intl") && IntlConstructors.Contains(name))
            {
                foreach (var argument in call.Arguments)
                    Visit(argument);
                CheckIntlLocale(call, name, call.Arguments);
                return true;
            }

            if (LocaleMethods.Contains(name))
            {
                Visit(receiver);
                foreach (var argument in call.Arguments)
                    Visit(argument);
                if (call.Arguments.Count == 0 || IsUndefined(call.Arguments[0]))
                    Issues.Add(LocaleRefusal(call, name));
                else if (IsKnownDate(receiver) && !HasTimeZoneOption(call.Arguments, 1))
                    ZoneDependent(call, DateUse.ZoneFormat, ZoneOption(call.Arguments));
                return true;
            }

            if (name == "localeCompare")
            {
                Visit(receiver);
                foreach (var argument in call.Arguments)
                    Visit(argument);
                if (call.Arguments.Count < 2 || IsUndefined(call.Arguments[1]))
                    Issues.Add(LocaleRefusal(call, name));
                return true;
            }

            if (LocalDateMethods.Contains(name))
            {
                Visit(receiver);
                foreach (var argument in call.Arguments)
                    Visit(argument);
                if (name is "toDateString" or "toTimeString")
                    ZoneDependent(call, DateUse.LocalFormat, null);
                // Behind a deeper optional chain (a?.b.getHours()), Elsa 3 short-circuited only when a was null: the
                // helper cannot tell, so the call is not rewritten.
                else if (!callee.Optional && IsOptionalChain(callee.Object))
                    ZoneDependent(call, DateUse.LocalField, null);
                else
                    ZoneDependent(call, DateUse.LocalField, () => WrapLocalCall(call, callee, name));
                return true;
            }

            if (name == "toString" && call.Arguments.Count == 0)
            {
                // The receiver is visited first: a converted date-typed read is known as a date once it is rewritten.
                Visit(receiver);
                if (IsKnownDate(receiver))
                    ZoneDependent(call, DateUse.LocalFormat, null);
                return true;
            }

            return false;
        }

        /// <summary><c>new Date(...)</c>: no argument, a number, a date or text with an offset is an instant (FR-021).</summary>
        private void VisitDateConstruction(NewExpression construction)
        {
            foreach (var argument in construction.Arguments)
                Visit(argument);

            var arguments = construction.Arguments;
            if (arguments.Count == 0)
                return;
            if (arguments.Count == 1 && arguments[0] is not SpreadElement)
            {
                var argument = arguments[0];
                if (IsZoneIndependentDateArgument(argument))
                    return;
                ZoneDependent(construction, DateUse.Parse, () =>
                {
                    Edits.Add(new SourceEdit(argument.Start, argument.Start, $"{Helper()}.from("));
                    Edits.Add(new SourceEdit(argument.End, argument.End, ")"));
                });
                return;
            }

            // A spread (new Date(...parts)) may be one value or the fields: it cannot be rewritten faithfully.
            if (arguments.Any(argument => argument is SpreadElement))
            {
                ZoneDependent(construction, DateUse.LocalConstructor, null);
                return;
            }

            ZoneDependent(construction, DateUse.LocalConstructor, () =>
            {
                Edits.Add(new SourceEdit(arguments[0].Start, arguments[0].Start, $"{Helper()}.local("));
                Edits.Add(new SourceEdit(arguments[^1].End, arguments[^1].End, ")"));
            });
        }

        /// <summary>FR-033: an <c>Intl</c> constructor needs an explicit locale; a date format without a zone is zone-dependent.</summary>
        private void CheckIntlLocale(Node node, string constructor, IReadOnlyList<Node> arguments)
        {
            if (arguments.Count == 0 || IsUndefined(arguments[0]))
                Issues.Add(LocaleRefusal(node, $"Intl.{constructor}"));
            else if (constructor == "DateTimeFormat" && !HasTimeZoneOption(arguments, 1))
                ZoneDependent(node, DateUse.ZoneFormat, ZoneOption(arguments));
        }

        /// <summary>
        /// Under <c>SourceTimeZone</c>, locale text on a date names the Elsa 3 server's zone explicitly: a
        /// <c>{ timeZone }</c> options argument is added, or <c>timeZone</c> is added to a literal options object. Null
        /// when the options are not a literal, which is refused.
        /// </summary>
        private Action? ZoneOption(IReadOnlyList<Node> arguments)
        {
            var zone = JsonSerializer.Serialize(SourceTimeZone);
            if (arguments.Count == 1 && arguments[0] is not SpreadElement)
                return () => Edits.Add(new SourceEdit(arguments[0].End, arguments[0].End, $", {{ timeZone: {zone} }}"));
            if (arguments.Count == 2 && IsUndefined(arguments[1]))
                return () => Edits.Add(new SourceEdit(arguments[1].Start, arguments[1].End, $"{{ timeZone: {zone} }}"));
            if (arguments.Count == 2 && arguments[1] is ObjectExpression options)
                return () => Edits.Add(new SourceEdit(options.Start + 1, options.Start + 1, $" timeZone: {zone},"));
            return null;
        }

        /// <summary>The zone helper's name; a rewrite that calls it writes the helper into the expression once.</summary>
        private string Helper()
        {
            _usesZonedHelper = true;
            return Elsa3ZonedDateHelper.Name;
        }

        /// <summary>
        /// Applies the date interpretation to zone-dependent usage (FR-022 to FR-024): refused under <c>Refuse</c>;
        /// converted with a warning under <c>AssumeUtc</c>; under <c>SourceTimeZone</c> rewritten with the zone in the
        /// code, except local text, which depends on the Elsa 3 server's operating system and is refused.
        /// <paramref name="rewrite"/> adds its edits after the node's children were visited, so it wraps theirs.
        /// </summary>
        private void ZoneDependent(Node node, DateUse use, Action? rewrite)
        {
            var at = Position(node);
            var what = use switch
            {
                DateUse.Parse => $"parses a date from text at {at}: text without an offset is a local time, and text that is not a literal may have none",
                DateUse.LocalFormat => $"formats a date as local text at {at}",
                DateUse.ZoneFormat => $"formats a date with a locale but no timeZone at {at}, which uses the local time zone",
                DateUse.LocalConstructor => $"builds a date from local date and time fields at {at}",
                _ => $"reads or changes local date and time at {at}",
            };
            var isText = use is DateUse.LocalFormat or DateUse.ZoneFormat;

            switch (DateInterpretation)
            {
                case Elsa3DateInterpretation.AssumeUtc:
                    AppliedDateInterpretation = true;
                    Warnings.Add(new Elsa3ExpressionRewriteIssue(
                        Elsa3ImportDiagnosticCodes.DateAssumedUtc,
                        $"JavaScript {what}. It is converted as if the Elsa 3 server ran on UTC (date interpretation AssumeUtc); the result differs from Elsa 3 if that server was not on UTC.",
                        "If the Elsa 3 server was not on UTC, set the date interpretation to SourceTimeZone with its IANA time zone and convert again."));
                    return;
                case Elsa3DateInterpretation.SourceTimeZone when rewrite is not null:
                    AppliedDateInterpretation = true;
                    if (IsDeclared(Elsa3ZonedDateHelper.Name))
                    {
                        Issues.Add(new Elsa3ExpressionRewriteIssue(
                            Elsa3ImportDiagnosticCodes.AmbiguousReference,
                            $"JavaScript declares its own '{Elsa3ZonedDateHelper.Name}'. The converter adds a helper of that name, which computes dates in the Elsa 3 server's time zone, and the script's own declaration would hide it.",
                            "In Elsa 3, give the script's own declaration another name everywhere the script uses it, and run the migration again."));
                        return;
                    }

                    rewrite();
                    return;
                case Elsa3DateInterpretation.SourceTimeZone when !isText:
                    Issues.Add(new Elsa3ExpressionRewriteIssue(
                        Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                        $"JavaScript {what}, which the converter cannot rewrite into the Elsa 3 server's zone.",
                        "Pass the date fields as separate arguments (new Date(year, month, day, ...)) instead of spreading them, and read a value reached through ?. into a variable before calling its date method, in the Elsa 3 workflow before import."));
                    return;
                case Elsa3DateInterpretation.SourceTimeZone:
                    Issues.Add(new Elsa3ExpressionRewriteIssue(
                        Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                        $"JavaScript {what}. Elsa 3's text depended on the server's time zone and operating system (for example 'GMT+0100 (Central European Standard Time)'), which Elsa 4 cannot reproduce.",
                        "Use toISOString(), or Intl.DateTimeFormat or toLocaleString with an explicit locale and timeZone (the Elsa 3 server's IANA time zone), in the Elsa 3 workflow before import."));
                    return;
                default:
                    Issues.Add(new Elsa3ExpressionRewriteIssue(
                        Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                        $"JavaScript {what}. Elsa 3 evaluated it in its server's time zone; Elsa 4 evaluates every expression in UTC, and the converter's date interpretation is Refuse.",
                        isText
                            ? "Set the Elsa 3 converter's date interpretation to AssumeUtc to accept UTC, or rewrite it in the Elsa 3 workflow with toISOString() or with an explicit locale and timeZone, before import."
                            : "Set the Elsa 3 converter's date interpretation to SourceTimeZone with the Elsa 3 server's IANA time zone (for example 'Europe/Amsterdam'), or to AssumeUtc to accept UTC; or rewrite it in the Elsa 3 workflow with UTC methods (getUTCHours) or an explicit offset, before import."));
                    return;
            }
        }

        /// <summary><c>R.name(args)</c> becomes <c>__elsa3Tz.call(R, "name", [args])</c> (FR-023).</summary>
        private void WrapLocalCall(CallExpression call, MemberExpression callee, string name)
        {
            // The member's dot (or ?.) and the call's opening parenthesis, found by skipping whitespace and comments from the
            // parser's node ranges: a comment may itself hold a '.' or '('. From the dot, so a parenthesized receiver keeps
            // its closing parenthesis.
            var dot = SkipTrivia(callee.Object.End, skipClosingParentheses: true);
            var open = SkipTrivia(callee.Property.End, skipClosingParentheses: false);
            if (Source.AsSpan(open).StartsWith("?."))
                open = SkipTrivia(open + 2, skipClosingParentheses: false);
            // An optional chain (d?.getHours(), a?.b.getDate()) gives undefined for a null receiver, as it did in Elsa 3.
            var optional = callee.Optional;
            Edits.Add(new SourceEdit(call.Start, call.Start, $"{Helper()}.call("));
            Edits.Add(new SourceEdit(dot, open + 1, $", {JsonSerializer.Serialize(name)}, ["));
            Edits.Add(new SourceEdit(call.End - 1, call.End, optional ? "], true)" : "])"));
        }

        /// <summary>
        /// The first position at or after <paramref name="position"/> that is not whitespace or a comment (and, when asked,
        /// not the closing parenthesis of a parenthesized receiver).
        /// </summary>
        private int SkipTrivia(int position, bool skipClosingParentheses)
        {
            // Called right after a token, so a line has started only once a line terminator is passed: an HTML-like
            // closing comment (-->) counts only at the start of a line (ECMAScript Annex B, which a script parse allows).
            var lineStart = false;
            while (position < Source.Length)
            {
                var character = Source[position];
                var span = Source.AsSpan(position);
                if (IsLineTerminator(character))
                {
                    lineStart = true;
                    position++;
                }
                // U+FEFF is JavaScript whitespace, which char.IsWhiteSpace does not count.
                else if (char.IsWhiteSpace(character) || character == '\uFEFF' || skipClosingParentheses && character == ')')
                    position++;
                else if (span.StartsWith("//") || span.StartsWith("<!--") || lineStart && span.StartsWith("-->"))
                {
                    var end = Source.IndexOfAny(['\n', '\r', '\u2028', '\u2029'], position);
                    position = end < 0 ? Source.Length : end;
                }
                else if (span.StartsWith("/*"))
                {
                    var end = Source.IndexOf("*/", position + 2, StringComparison.Ordinal);
                    if (end < 0)
                        return Source.Length;
                    if (Source.AsSpan(position, end - position).IndexOfAny(['\n', '\r', '\u2028', '\u2029']) >= 0)
                        lineStart = true;
                    position = end + 2;
                }
                else
                    return position;
            }

            return position;
        }

        private static bool IsLineTerminator(char character) => character is '\n' or '\r' or '\u2028' or '\u2029';

        /// <summary>
        /// Whether the receiver contains an optional link (<c>a?.b</c>) of the same chain. A parenthesized chain ends there,
        /// and an optional call (<c>d.getHours?.()</c>) does not guard its receiver.
        /// </summary>
        private static bool IsOptionalChain(Node receiver) => receiver switch
        {
            MemberExpression member => member.Optional || IsOptionalChain(member.Object),
            CallExpression call => call.Optional || IsOptionalChain(call.Callee),
            _ => false,
        };

        /// <summary>Whether <paramref name="node"/> is known to be a <c>Date</c>: a construction, a rewritten date value or an alias.</summary>
        private bool IsKnownDate(Node node) => node switch
        {
            NewExpression { Callee: Identifier { Name: "Date" } } => !IsDeclared("Date"),
            Identifier alias => IsDateAlias(alias.Name),
            _ => _dateReads.Contains(node),
        };

        /// <summary>A one-argument construction that is an instant whatever the zone: a number, a date or offset text.</summary>
        private bool IsZoneIndependentDateArgument(Node argument) => argument switch
        {
            Literal { Value: string } => IsZoneIndependentText(argument),
            // ISO 8601 text of an instant always carries Z.
            CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "toISOString" or "toJSON" } } } => true,
            _ => IsNumber(argument) || IsKnownDate(argument),
        };

        /// <summary>
        /// An expression known to give a number, as epoch milliseconds do: a number literal, arithmetic on numbers,
        /// <c>Date.now()</c>, <c>Date.UTC(...)</c>, <c>Date.parse(...)</c> (classified on its own), <c>getTime()</c> or
        /// <c>valueOf()</c>. A <c>+</c> is a number only when both operands are; otherwise it may join text.
        /// </summary>
        private bool IsNumber(Node node) => node switch
        {
            Literal { Value: string } => false,
            Literal => true,
            UnaryExpression { Operator: Operator.UnaryNegation or Operator.UnaryPlus } => true,
            BinaryExpression { Operator: Operator.Subtraction or Operator.Multiplication or Operator.Division or Operator.Remainder } => true,
            // A + is a number when both operands are, or when one is and the other cannot be text or a date
            // (Date.now() + ms, d.getTime() + offset).
            BinaryExpression { Operator: Operator.Addition } addition =>
                IsNumber(addition.Left) && IsNumber(addition.Right) ||
                IsEpoch(addition.Left) && MayBeNumber(addition.Right) ||
                MayBeNumber(addition.Left) && IsEpoch(addition.Right),
            CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Date" }, Property: Identifier { Name: "now" or "UTC" or "parse" } } } => !IsDeclared("Date"),
            CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "getTime" } } } => true,
            CallExpression { Callee: MemberExpression { Computed: false, Object: var receiver, Property: Identifier { Name: "valueOf" } } } => IsKnownDate(receiver),
            _ => false,
        };

        /// <summary>Epoch milliseconds: <c>Date.now()</c>, <c>Date.UTC(...)</c>, <c>getTime()</c>, or <c>valueOf()</c> of a known date.</summary>
        private bool IsEpoch(Node node) => node switch
        {
            CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Date" }, Property: Identifier { Name: "now" or "UTC" } } } => !IsDeclared("Date"),
            CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "getTime" } } } => true,
            CallExpression { Callee: MemberExpression { Computed: false, Object: var receiver, Property: Identifier { Name: "valueOf" } } } => IsKnownDate(receiver),
            _ => false,
        };

        /// <summary>An operand that is not visibly text or a date: a literal string, a template or a known date.</summary>
        private bool MayBeNumber(Node node) => node is not (Literal { Value: string } or TemplateLiteral) && !IsKnownDate(node);

        /// <summary>A literal date text that carries <c>Z</c> or an offset, or is date-only, which ECMAScript reads as UTC.</summary>
        private static bool IsZoneIndependentText(Node argument)
        {
            var text = argument switch
            {
                Literal { Value: string literal } => literal,
                TemplateLiteral { Expressions.Count: 0 } template => template.Quasis[0].Value.Cooked,
                _ => null,
            };
            return text is not null && (DateOnlyText.IsMatch(text) || OffsetText.IsMatch(text));
        }

        private static readonly System.Text.RegularExpressions.Regex DateOnlyText = new(@"^\s*[+-]?\d{4,6}(?:-\d{2}(?:-\d{2})?)?\s*$");

        // An offset follows a time (09:15Z, 09:15:00+01:00), or is named (GMT+0100, UTC). The trailing "-2026" of a
        // day-month-year text is not one.
        private static readonly System.Text.RegularExpressions.Regex OffsetText =
            new(@"(?:\d:\d{2}(?::\d{2}(?:\.\d+)?)?\s*(?:[zZ]|[+-]\d{2}(?::?\d{2})?)|\b(?:UTC|GMT|UT)\b[^()]*)\s*(?:\([^)]*\))?\s*$");

        private static bool IsUndefined(Node node) => node is Identifier { Name: "undefined" };

        private static bool HasTimeZoneOption(IReadOnlyList<Node> arguments, int index) =>
            arguments.Count > index && arguments[index] is ObjectExpression options &&
            options.Properties.OfType<Property>().Any(property => property.Key is Identifier { Name: "timeZone" } or Literal { Value: "timeZone" });

        private Elsa3ExpressionRewriteIssue LocaleRefusal(Node node, string name) => new(
            Elsa3ImportDiagnosticCodes.ForbiddenCapability,
            $"JavaScript calls '{name}' without an explicit locale at {Position(node)}. Elsa 3 used the server's culture; Elsa 4 uses the invariant culture.",
            "Pass an explicit locale (for example 'nl-NL') in the Elsa 3 workflow before import.");

        /// <summary>
        /// Where <paramref name="node"/> is in the Elsa 3 source. A message names the place, never the script text it
        /// holds (spec 1237 FR-019).
        /// </summary>
        private static string Position(Node node) =>
            $"line {node.Location.Start.Line}, column {node.Location.Start.Column + 1}";

        /// <summary>
        /// <c>crypto.randomUUID</c>, which Elsa 3 did not provide. The clock and <c>Math.random</c> convert (spec 1223
        /// FR-001, FR-014).
        /// </summary>
        private bool IsNondeterministicCall(MemberExpression member) =>
            member.Object is Identifier root && !IsDeclared(root.Name) &&
            member.Property is Identifier property &&
            root.Name.Equals("crypto", StringComparison.Ordinal) && property.Name.Equals("randomUUID", StringComparison.Ordinal);
    }

    private static class LiquidTokenScanner
    {
        public static IReadOnlyList<LiquidRootToken> Scan(string source)
        {
            var result = new List<LiquidRootToken>();
            var index = 0;
            string? suppressedBlock = null;
            while (index < source.Length - 1)
            {
                if (source[index] != '{' || source[index + 1] is not ('{' or '%'))
                {
                    index++;
                    continue;
                }

                var statementTag = source[index + 1] == '%';
                var contentStart = index + 2;
                var contentEnd = FindTagEnd(source, contentStart, statementTag ? '%' : '}');
                if (contentEnd < 0)
                    break;

                var tagName = statementTag ? ReadFirstTagIdentifier(source, contentStart, contentEnd) : null;
                if (suppressedBlock is not null)
                {
                    if (tagName?.Equals($"end{suppressedBlock}", StringComparison.OrdinalIgnoreCase) == true)
                        suppressedBlock = null;
                    index = contentEnd + 2;
                    continue;
                }

                if (tagName is "comment" or "raw")
                {
                    suppressedBlock = tagName;
                    index = contentEnd + 2;
                    continue;
                }

                ScanTag(source, contentStart, contentEnd, result);
                index = contentEnd + 2;
            }
            return result;
        }

        private static void ScanTag(string source, int start, int end, ICollection<LiquidRootToken> result)
        {
            var index = start;
            while (index < end)
            {
                if (source[index] is '\'' or '"')
                {
                    index = Math.Min(SkipQuoted(source, index), end);
                    continue;
                }
                if (!IsIdentifierStart(source[index]))
                {
                    index++;
                    continue;
                }

                var rootStart = index;
                var root = ReadIdentifier(source, ref index);
                var cursor = SkipWhitespace(source, index);
                if (cursor >= end || source[cursor] != '.')
                    continue;
                cursor = SkipWhitespace(source, cursor + 1);
                if (cursor >= end || !IsIdentifierStart(source[cursor]))
                    continue;
                var memberStart = cursor;
                var member = ReadIdentifier(source, ref cursor);
                result.Add(new LiquidRootToken(rootStart, memberStart, root, member));
            }
        }

        private static int FindTagEnd(string source, int index, char closingPrefix)
        {
            while (index < source.Length - 1)
            {
                if (source[index] is '\'' or '"')
                {
                    index = SkipQuoted(source, index);
                    continue;
                }
                if (source[index] == closingPrefix && source[index + 1] == '}')
                    return index;
                index++;
            }
            return -1;
        }

        private static string? ReadFirstTagIdentifier(string source, int start, int end)
        {
            var index = SkipWhitespace(source, start);
            if (index >= end || !IsIdentifierStart(source[index]))
                return null;
            return ReadIdentifier(source, ref index);
        }

        private static int SkipQuoted(string source, int index)
        {
            var quote = source[index++];
            while (index < source.Length)
            {
                if (source[index] == '\\')
                {
                    index += 2;
                    continue;
                }
                if (source[index++] == quote)
                    break;
            }
            return index;
        }

        private static int SkipWhitespace(string source, int index)
        {
            while (index < source.Length && char.IsWhiteSpace(source[index]))
                index++;
            return index;
        }

        private static string ReadIdentifier(string source, ref int index)
        {
            var start = index++;
            while (index < source.Length && (char.IsLetterOrDigit(source[index]) || source[index] is '_' or '-'))
                index++;
            return source[start..index];
        }

        private static bool IsIdentifierStart(char character) => char.IsLetter(character) || character == '_';
    }

    private sealed record SourceEdit(int Start, int End, string Replacement);
    private sealed record LiquidRootEdit(string Root, string Member, string? Replacement = null)
    {
        /// <summary>Source text right after the member that the replacement also consumes (spec 1245: <c>.Output</c>).</summary>
        public string? Trailing { get; init; }
    }
    private sealed record LiquidRootToken(int Start, int MemberStart, string Root, string Member);
}

/// <summary>How an Elsa 3 JavaScript source is evaluated in Elsa 4.</summary>
public enum Elsa3JavaScriptMode
{
    /// <summary>An expression bound to an input: Elsa 4 evaluates one parenthesized expression.</summary>
    Expression,

    /// <summary>A RunJavaScript body: Elsa 4 runs it as a function body that must return its value.</summary>
    Script,
}

public enum Elsa3AmbientReferenceKind
{
    WorkflowRequest,
    Variable,
    ActivityResult,

    /// <summary>
    /// A call <c>get{Name}()</c> to a function Elsa 3 generated per variable or workflow input; <c>Name</c> is the
    /// callee without <c>get</c>, as written. The resolver decides which declaration Elsa 3 bound it to.
    /// </summary>
    GeneratedAccessor,

    /// <summary>
    /// A call <c>set{Name}(value)</c> to a setter Elsa 3 generated per variable; <c>Name</c> is the callee without
    /// <c>set</c>, as written. Elsa 3 generated no setter for a standalone workflow's input or for an activity output; in a
    /// reusable run it declared each input as a variable, with a setter (spec 247 R-2).
    /// </summary>
    GeneratedSetter,

    /// <summary>
    /// A read <c>args.&lt;name&gt;</c> of an Elsa 3 evaluator argument. Elsa 4 has none, except where the conversion
    /// gives the value another source: a bulk dispatch's item in its correlation function (spec 1242 FR-015).
    /// </summary>
    EvaluatorArgument,
}

public sealed record Elsa3AmbientReference(Elsa3AmbientReferenceKind Kind, string Name);

public sealed class Elsa3ExpressionParameterResolution
{
    private Elsa3ExpressionParameterResolution(ExpressionParameterBinding? binding, Elsa3ExpressionRewriteIssue? issue, string? variableName = null)
    {
        Binding = binding;
        Issue = issue;
        VariableName = variableName;
    }

    public bool Succeeded => Binding is not null;
    public ExpressionParameterBinding? Binding { get; }
    public Elsa3ExpressionRewriteIssue? Issue { get; }

    /// <summary>
    /// The name an Elsa 4 script reads the resolved variable by, spelled as declared (spec 1222 FR-026): a workflow
    /// variable's name, or a loop's iteration value (<c>currentItem</c>, <c>index</c>). Null for any other read.
    /// </summary>
    public string? VariableName { get; }

    /// <summary>
    /// What the value was in an Elsa 3 script, from its Elsa 3 type (spec 1223 FR-016, FR-032): a date is rewritten to a
    /// <c>Date</c>; a live .NET object is checked by the .NET-usage analysis.
    /// </summary>
    public Elsa3ScriptValueKind ScriptValueKind { get; private init; }

    public static Elsa3ExpressionParameterResolution Success(
        ExpressionParameterBinding binding,
        Elsa3ScriptValueKind scriptValueKind = Elsa3ScriptValueKind.Json) =>
        new(binding, null) { ScriptValueKind = scriptValueKind };

    /// <summary>A resolved variable read, which an Elsa 4 script reads as <c>variables.&lt;variableName&gt;</c>.</summary>
    public static Elsa3ExpressionParameterResolution SuccessVariable(
        VariableExpressionParameterBinding binding,
        string variableName,
        Elsa3ScriptValueKind scriptValueKind = Elsa3ScriptValueKind.Json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(variableName);
        return new(binding, null, variableName) { ScriptValueKind = scriptValueKind };
    }
    public static Elsa3ExpressionParameterResolution Failure(Elsa3ExpressionRewriteIssue issue) => new(null, issue);

    /// <summary>
    /// Whether the reference has no Elsa 3 source at all, as opposed to a source that is ambiguous or refused: a
    /// <c>get{Name}()</c> that Elsa 3 generated for no variable, input or activity output.
    /// </summary>
    internal bool NoSource { get; private init; }

    /// <summary>A failure because nothing in the Elsa 3 definition is the reference's source.</summary>
    internal static Elsa3ExpressionParameterResolution NotFound(Elsa3ExpressionRewriteIssue issue) => new(null, issue) { NoSource = true };

    /// <summary>
    /// For a resolved variable read: the variable holds an Elsa 3 ExecuteWorkflow result, so the read is rewritten per spec
    /// 1245 FR-010 rather than read as the variable.
    /// </summary>
    public Elsa3WrappedResultRead? WrappedResult { get; private init; }

    internal Elsa3ExpressionParameterResolution WithWrappedResult(Elsa3WrappedResultRead read) =>
        new(Binding, Issue, VariableName) { ScriptValueKind = ScriptValueKind, NoSource = NoSource, WrappedResult = read };
}

/// <summary>
/// Why an expression does not convert, or what changed when it did: a stable code, a message, guidance and, for a
/// component issue, its metadata (<see cref="Elsa3MigrationDiagnosticMetadataKeys.ComponentName"/>), which the diagnostic
/// built from it carries.
/// </summary>
public sealed record Elsa3ExpressionRewriteIssue(string Code, string Message, string Guidance, IReadOnlyDictionary<string, string>? Metadata = null)
{
    /// <summary>
    /// A call or value reference of a global a registered host function could provide (spec 1237 FR-016a): an undeclared
    /// custom Elsa 3 global, or a refused Elsa 3 built-in a host function may take over. It names the function as data.
    /// </summary>
    internal static Elsa3ExpressionRewriteIssue HostFunctionMissing(string functionName, string message, string guidance) =>
        new(Elsa3ImportDiagnosticCodes.HostFunctionMissing, message, guidance,
            new Dictionary<string, string>(StringComparer.Ordinal) { [Elsa3MigrationDiagnosticMetadataKeys.ComponentName] = functionName });
}

/// <summary>One variable write a JavaScript source makes (spec 1245 FR-010).</summary>
/// <param name="Kind">How the source names the variable.</param>
/// <param name="Name">The literal variable name, or the accessor suffix of <c>set{Name}</c>/<c>get{Name}</c>; null when computed.</param>
internal sealed record Elsa3ScriptVariableWrite(Elsa3ScriptWriteKind Kind, string? Name);

internal enum Elsa3ScriptWriteKind
{
    /// <summary>A literal variable name: <c>setVariable('V', …)</c>, <c>variables.V… =</c>, <c>getVariable('V').x =</c>.</summary>
    VariableName,

    /// <summary>A generated setter <c>set{Name}(…)</c>.</summary>
    Setter,

    /// <summary>A member of a generated accessor's value: <c>get{Name}().x =</c>.</summary>
    Accessor,

    /// <summary>A computed variable name: <c>setVariable(expr, …)</c>, <c>variables[expr] =</c>.</summary>
    Computed
}

public sealed class Elsa3ExpressionRewriteResult
{
    private Elsa3ExpressionRewriteResult(ExpressionDefinition? definition, IReadOnlyList<Elsa3ExpressionRewriteIssue> issues)
    {
        Definition = definition;
        Issues = issues;
    }

    public bool Succeeded => Definition is not null && Issues.Count == 0;
    public ExpressionDefinition? Definition { get; }
    public IReadOnlyList<Elsa3ExpressionRewriteIssue> Issues { get; }

    /// <summary>
    /// Script mode: the body ends with a statement, so Elsa 3's completion value (for example of a trailing
    /// <c>if</c>) has no <c>return</c> in Elsa 4 and the converted script returns nothing.
    /// </summary>
    public bool CompletionValueLost { get; private init; }

    /// <summary>Script mode: how Elsa 3 <c>setOutcome</c> / <c>setOutcomes</c> were converted; null when the script calls neither.</summary>
    public Elsa3ScriptOutcomeConversion? ScriptOutcomes { get; private init; }

    /// <summary>Whether the converted source reads variables by a computed name (spec 1222 FR-027), served by the run-time lookup.</summary>
    public bool HasComputedVariableRead { get; private init; }

    /// <summary>Behaviour warnings of a successful conversion (spec 1223 FR-009, FR-022): it converts, but differs.</summary>
    public IReadOnlyList<Elsa3ExpressionRewriteIssue> Warnings { get; private init; } = [];

    /// <summary>Whether the converter's date interpretation decided how the expression converted (spec 1223 FR-034).</summary>
    public bool AppliedDateInterpretation { get; private init; }

    internal bool MayAccessNativeCompletion { get; private init; }

    internal Elsa3ExpressionRewriteResult WithConversionNotes(
        IReadOnlyList<Elsa3ExpressionRewriteIssue> warnings, bool appliedDateInterpretation, bool mayAccessNativeCompletion) =>
        new(Definition, Issues)
        {
            CompletionValueLost = CompletionValueLost,
            ScriptOutcomes = ScriptOutcomes,
            HasComputedVariableRead = HasComputedVariableRead,
            Warnings = warnings.ToArray(),
            AppliedDateInterpretation = appliedDateInterpretation,
            MayAccessNativeCompletion = mayAccessNativeCompletion,
        };

    public static Elsa3ExpressionRewriteResult SuccessReading(
        bool computedVariableRead,
        ExpressionDefinition definition,
        bool completionValueLost = false,
        Elsa3ScriptOutcomeConversion? scriptOutcomes = null) =>
        new(definition, []) { CompletionValueLost = completionValueLost, ScriptOutcomes = scriptOutcomes, HasComputedVariableRead = computedVariableRead };

    public static Elsa3ExpressionRewriteResult Success(
        ExpressionDefinition definition,
        bool completionValueLost = false,
        Elsa3ScriptOutcomeConversion? scriptOutcomes = null) =>
        new(definition, []) { CompletionValueLost = completionValueLost, ScriptOutcomes = scriptOutcomes };
    public static Elsa3ExpressionRewriteResult Failure(params Elsa3ExpressionRewriteIssue[] issues) => new(null, issues);
    public static Elsa3ExpressionRewriteResult Failure(IEnumerable<Elsa3ExpressionRewriteIssue> issues) => new(null, issues.ToArray());
}

/// <summary>
/// The RunJavaScript node's Elsa 3 possible outcomes, for converting <c>setOutcome</c> / <c>setOutcomes</c>.
/// <paramref name="PossibleOutcomes"/> is null when an expression decides them.
/// </summary>
public sealed record Elsa3ScriptOutcomeContext(IReadOnlyList<string>? PossibleOutcomes);

/// <summary>
/// The outcomes a converted script selects that the node must declare: the literal names its setters pass, and the
/// catch-all it selects for a computed name outside the known set, when it has one (spec 1208 FR-027).
/// </summary>
public sealed record Elsa3ScriptOutcomeConversion(IReadOnlyList<string> LiteralOutcomes, string? CatchAll)
{
    // Scope-specific fidelity analysis uses groups, not the union of alternative singleton selections.
    internal bool HasInvalidLiteralSelection { get; init; }
    internal bool HasComputedSelectionSet { get; init; }
    /// <summary>The catch-all outcome's name, unless the node already uses it.</summary>
    public const string CatchAllOutcome = "Unlisted outcome";
}

public static class Elsa3ImportDiagnosticCodes
{
    public const string DanglingReference = "VF-IMP-001";
    public const string AmbiguousReference = "VF-IMP-002";
    public const string CrossFrameReference = "VF-IMP-003";
    public const string UnresolvableReferenceShape = "VF-IMP-004";
    public const string ForbiddenCapability = "VF-IMP-005";
    public const string IdentityNormalization = "ELS3-STATE-IDENTITY-NORMALIZATION";
    public const string DynamicAccessor = "VF-IMP-006";
    public const string UnsupportedShape = "VF-IMP-007";
    public const string IncompatibleValue = "VF-IMP-008";
    public const string LiveInstanceState = "VF-IMP-009";

    /// <summary>A literal variable read would resolve to another declaration in Elsa 4 than in Elsa 3 (spec 1222 FR-031): refused.</summary>
    public const string ResolutionDiffers = "VF-IMP-010";

    /// <summary>Warning: a computed variable read could reach a name declared in more than one visible scope (spec 1222 FR-031).</summary>
    public const string ShadowedCandidate = "VF-IMP-011";

    /// <summary>
    /// A script uses a member of a value that was a live .NET object in Elsa 3, a .NET type, or a .NET-style member
    /// (spec 1223 FR-016 to FR-018): refused, because Elsa 4 values are JSON.
    /// </summary>
    public const string DotNetMemberUsage = "VF-IMP-012";

    /// <summary>Warning: Elsa 3's <c>toJson</c> was converted to <c>JSON.stringify</c>, whose text can differ (spec 1223 FR-009).</summary>
    public const string ToJsonRewritten = "ELS3-BEHAVIOUR-TOJSON-STRINGIFY";

    /// <summary>Warning: local date and time converted as UTC under the date interpretation AssumeUtc (spec 1223 FR-022).</summary>
    public const string DateAssumedUtc = "ELS3-BEHAVIOUR-DATE-ASSUMED-UTC";

    /// <summary>Info: the date interpretation the converter applied to a workflow's scripts (spec 1223 FR-034).</summary>
    public const string DateInterpretationApplied = "ELS3-DATE-INTERPRETATION";

    /// <summary>Info: a converted script selects a converter-declared catch-all for computed names outside its known set (spec 1208).</summary>
    public const string ScriptOutcomeCatchAll = "ELS3-SCRIPT-OUTCOME-CATCHALL";

    /// <summary>
    /// An untyped activity result is bound to a boolean, string or number input, and the import cannot show that Elsa 4
    /// gives the value Elsa 3 did (spec 1228 FR-023, FR-024): refused, with guidance.
    /// </summary>
    public const string UntypedResultIntoTypedInput = "ELS3-UNTYPED-RESULT";

    /// <summary>
    /// A Run JavaScript script sets a variable the workflow does not declare; Elsa 3 created it on its first write, Elsa 4
    /// never creates a variable (spec 1231 FR-033): refused, with guidance to declare it.
    /// </summary>
    public const string SetterOfUndeclaredVariable = "ELS3-SETTER-UNDECLARED-VARIABLE";

    /// <summary>
    /// Info: a variable's Elsa 3 type is not registered in Elsa 4, so its Elsa 4 type is Any (#5666). It keeps its type
    /// once an Elsa 4 feature registers the type and the workflow is converted again.
    /// </summary>
    public const string VariableTypeUnregistered = "ELS3-VARIABLE-TYPE-UNREGISTERED";

    /// <summary>
    /// Error: a variable, input or output used Elsa 3's Memory storage driver, which never persisted its value, and Elsa 4
    /// persists every one (docs/migration/elsa3-storage-drivers.md). Metadata: VariableName,
    /// InputName or OutputName, StorageDriverType (the Elsa 3 driver type), ComponentKind (storage-driver) and
    /// ComponentName (the same driver type, for the migration report's component inventory).
    /// </summary>
    public const string MemoryStorageUnsupported = "ELS3-MEMORY-STORAGE-UNSUPPORTED";

    /// <summary>
    /// Warning: a script turns a value that can be a JSON object into text. Elsa 3 gave JSON, Elsa 4 gives "[object Object]"
    /// (#6676).
    /// </summary>
    public const string ObjectAsText = "ELS3-BEHAVIOUR-OBJECT-AS-TEXT";

    /// <summary>Warning: a Liquid template reads a member of an uploaded file, which was nothing in Elsa 3's Liquid.</summary>
    public const string LiquidFileMember = "ELS3-BEHAVIOUR-LIQUID-FILE-MEMBER";

    /// <summary>
    /// Error: a variable, input or output uses a custom Elsa 3 storage driver, which kept its value outside the workflow
    /// instance. Elsa 4 persists every such member with the instance, so the definition is refused; the migrator decides in
    /// Elsa 3 whether it may be stored there (docs/migration/elsa3-storage-drivers.md).
    /// Metadata: VariableName, InputName or OutputName, StorageDriverType (the Elsa 3 driver type), ComponentKind
    /// (storage-driver) and ComponentName (the same driver type, for the migration report's component inventory).
    /// </summary>
    public const string CustomStorageDriverUnsupported = "ELS3-CUSTOM-STORAGE-DRIVER-UNSUPPORTED";

    /// <summary>
    /// A script uses an Elsa 3 global that a host function replaces (#5664) other than in a direct call: aliased, passed as
    /// a callback or stored (#5691). The converter rewrites only direct calls, so this is refused, with guidance to call the
    /// function directly.
    /// </summary>
    public const string ReplacedFunctionReference = "ELS3-REPLACED-FUNCTION-REFERENCE";

    /// <summary>
    /// An input expression changes a value it read from a variable, through a local name or a member (#5894): Elsa 4 input
    /// expressions only read (spec 1228 FR-006a), so the converted workflow would fault with VF-BIND-001. Refused, with
    /// guidance to move the change into a Run JavaScript step or to change a local copy.
    /// </summary>
    public const string InputChangesVariable = "ELS3-INPUT-CHANGES-VARIABLE";

    /// <summary>
    /// A Set Variable activity writes a typed variable from an expression. Elsa 3 converted what the expression gave to
    /// the variable's type when it stored it; Elsa 4 does not convert on a write, and choosing a conversion for the
    /// author is not the converter's to do. Refused, with guidance to make the variable Object in Elsa 3 and to check
    /// what the expression gives and who reads the variable. A Liquid template into a String variable converts.
    /// </summary>
    public const string SetVariableTypedFromExpression = "ELS3-SET-VARIABLE-TYPED-FROM-EXPRESSION";

    /// <summary>
    /// An activity output is captured into a variable of another type (a Run JavaScript result, typed Object, into a
    /// String variable). Elsa 3 converted the value only when it loaded the workflow again; Elsa 4 does not convert on a capture, and
    /// choosing a conversion for the author is not the converter's to do. Refused, in a standalone workflow and in a
    /// reusable one, with guidance to give the variable the output's type or Object in Elsa 3 and to check its readers.
    /// The same type, <c>Int32?</c> into <c>Int32</c>, and a capture into an Object variable convert.
    /// </summary>
    public const string CaptureIntoAnotherType = "ELS3-CAPTURE-INTO-ANOTHER-TYPE";

    /// <summary>
    /// A script calls, or uses as a value, a global no Elsa 4 built-in and no registered host function provides, and that a
    /// host function could provide (an undeclared Elsa 3 custom global, or a refused Elsa 3 built-in a host function may
    /// take over; spec 1237 FR-016a): refused until the host registers a host function of that member name. Metadata:
    /// ComponentName (the function name). Calls a host function cannot take over and forbidden capabilities keep
    /// <see cref="ForbiddenCapability"/>.
    /// </summary>
    public const string HostFunctionMissing = "ELS3-JS-HOST-FUNCTION-MISSING";
}
