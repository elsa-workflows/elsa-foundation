using System.Text.Json;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Expressions.JavaScript.Core.Exceptions;
using Elsa.Expressions.JavaScript.Jint.Contracts;
using Elsa.Expressions.JavaScript.Jint.Options;
using Microsoft.Extensions.Logging;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>What the functions of one evaluation are called with.</summary>
/// <param name="Values">The evaluation's values, which know the numbers that entered it lossy (spec 1228).</param>
/// <param name="Variables">The evaluation's variable reader, for a function that reads variables; null when it has none.</param>
/// <param name="Logger">Where a lossy argument is also logged.</param>
internal sealed record JavaScriptHostFunctionContext(
    IScriptValueEvaluation Values,
    IExpressionVariableReader? Variables,
    ILogger? Logger)
{
    /// <summary>
    /// The warnings the calls raised, reported by the evaluator after the run with its other warnings, so a protected
    /// read can still turn them into their protected form.
    /// </summary>
    public List<ExecutionWarning> Warnings { get; } = [];

    /// <summary>The calls made so far: each result enters the value bridge under a key of its own.</summary>
    public int Calls { get; set; }

    /// <summary>The libraries the evaluation read a function from, in the order it first did (spec 1252 FR-015).</summary>
    public List<JavaScriptLibrary> UsedLibraries { get; } = [];

    /// <summary>The step's warning channel, which takes the library records; null when the caller has none.</summary>
    public IExecutionWarningSink? LibraryRecords { get; init; }

    /// <summary>
    /// Notes that the evaluation read a function of <paramref name="library"/>. The first time, it reports one record:
    /// the library's namespace and hash, never its text (spec 1252 FR-015), as information on the step's warning
    /// channel. It is reported at the read, not after the run, so a step whose script then fails still shows which library it
    /// ran with. The record holds no value of the run, so its protected form is the record itself: a step that read
    /// a protected value keeps the namespace and the hash.
    /// </summary>
    public void Used(JavaScriptLibrary library)
    {
        if (UsedLibraries.Contains(library))
            return;
        UsedLibraries.Add(library);
        var record = new ExecutionWarning(
            JavaScriptValueDiagnostics.LibraryUsed,
            $"JavaScript library '{library.Namespace}' was used; its hash is {library.Hash}.",
            ExecutionWarningSeverity.Information,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["namespace"] = library.Namespace, ["hash"] = library.Hash });
        LibraryRecords?.Report(record with { ProtectedForm = record });
    }
}

/// <summary>
/// The registered .NET-implemented functions, checked against the naming rule (spec 1223 FR-027, ADR 0045 §5 D-5) and
/// installed into every evaluation, input bindings and scripts alike (FR-003). A built-in is a global of its own name;
/// a host function <c>acme.lookup</c> is member <c>lookup</c> of the read-only global object <c>acme</c>. Arguments and
/// results cross as JSON values (FR-011).
/// <para>
/// A function of an operator-supplied library (spec 1252) is a member of its namespace object too, but it is the
/// library's own JavaScript function, bound into the evaluation's engine: its arguments and results are the script's
/// own values, with no copy (spec 1252 FR-010).
/// </para>
/// </summary>
internal sealed class JavaScriptHostFunctions
{
    private readonly IReadOnlyList<JavaScriptHostFunctionDeclaration> _globals;
    private readonly IReadOnlyList<(string Root, IReadOnlyList<(string Member, JavaScriptHostFunctionDeclaration Declaration)> Members, IReadOnlyList<JavaScriptLibrary> Libraries)> _namespaces;

    public JavaScriptHostFunctions(IEnumerable<JavaScriptHostFunctionDeclaration> declarations, JavaScriptLibraries? libraries = null)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        libraries ??= JavaScriptLibraries.Empty;
        // A library function is registered as a declaration too (spec 1252 FR-018); a host that composes the catalog
        // from the built-ins alone gets them from the libraries.
        var all = declarations.Concat(libraries.Declarations).Distinct(ReferenceEqualityComparer.Instance).Cast<JavaScriptHostFunctionDeclaration>().ToArray();
        var host = all.Where(declaration => !libraries.Owns(declaration)).ToArray();
        ValidateLibraries(host, libraries);
        Validate(all);
        _globals = host.Where(declaration => !declaration.Name.Contains('.', StringComparison.Ordinal)).ToArray();
        var members = host
            .Where(declaration => declaration.Name.Contains('.', StringComparison.Ordinal))
            .ToLookup(declaration => declaration.Name[..declaration.Name.IndexOf('.', StringComparison.Ordinal)], StringComparer.Ordinal);
        var byNamespace = libraries.All.ToLookup(library => library.Namespace, StringComparer.Ordinal);
        _namespaces = members.Select(group => group.Key)
            .Concat(byNamespace.Select(group => group.Key))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(root => (root, (IReadOnlyList<(string, JavaScriptHostFunctionDeclaration)>)members[root]
                .Select(declaration => (declaration.Name[(root.Length + 1)..], declaration))
                .OrderBy(member => member.Item1, StringComparer.Ordinal)
                .ToArray(), (IReadOnlyList<JavaScriptLibrary>)byNamespace[root].ToArray()))
            .ToArray();
    }

    /// <summary>The names installed as globals: the built-ins and the namespace roots.</summary>
    public IEnumerable<string> GlobalNames => _globals.Select(declaration => declaration.Name)
        .Concat(JavaScriptBuiltInFunctions.ByteFunctionNames)
        .Concat(_namespaces.Select(item => item.Root));

    /// <summary>
    /// Fails when a library function takes the name of a registered host function, or when a library calls a host
    /// function that reads workflow variables (spec 1252 FR-009, FR-012): the message names the library and the function.
    /// </summary>
    private static void ValidateLibraries(IReadOnlyList<JavaScriptHostFunctionDeclaration> host, JavaScriptLibraries libraries)
    {
        foreach (var declaration in host)
        {
            if (libraries.TryGetLibrary(declaration.Name, out var library))
                throw new InvalidOperationException(
                    $"{library.Label} declares function '{declaration.Name}', which is also a registered host function. Each function name can be taken once; rename one of the two or give the library another namespace.");
        }

        var reading = host.Where(declaration => declaration.ReadsVariables).Select(declaration => declaration.Name).ToHashSet(StringComparer.Ordinal);
        if (reading.Count == 0)
            return;
        foreach (var library in libraries.All)
        {
            foreach (var (name, line) in library.QualifiedCalls)
            {
                if (reading.Contains(name))
                    throw new InvalidOperationException(
                        $"{library.Label} calls '{name}' on line {line}, a host function that reads workflow variables. A library function cannot read workflow state itself; call '{name}' in the script and pass the value as an argument.");
            }
        }
    }

    /// <summary>
    /// Fails with a message naming the function when a registration breaks the naming rule: a duplicate name, an
    /// unprefixed name that is not a built-in, a malformed name, or a namespace root that is reserved.
    /// </summary>
    public static void Validate(IReadOnlyList<JavaScriptHostFunctionDeclaration> declarations)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            var name = declaration.Name;
            if (!seen.Add(name))
                throw new InvalidOperationException($"JavaScript function '{name}' is registered more than once; each function name must be registered once.");

            var parts = name.Split('.');
            if (parts.Length == 1)
            {
                if (JavaScriptBuiltInFunctions.ByteFunctionNames.Contains(name))
                    throw new InvalidOperationException(
                        $"JavaScript function '{name}' is a byte built-in the engine installs itself; it cannot be registered.");
                if (!JavaScriptBuiltInFunctions.Names.Contains(name))
                    throw new InvalidOperationException(
                        $"JavaScript function '{name}' has no namespace prefix. Register a host function as '<namespace>.{name}' (for example 'acme.{name}'); only the built-in functions are unprefixed.");
                continue;
            }

            if (parts.Length != 2 || !parts.All(IsIdentifier))
                throw new InvalidOperationException(
                    $"JavaScript function '{name}' is not a valid name: use '<namespace>.<function>', both JavaScript identifiers.");
            if (IsReservedRoot(parts[0]))
                throw new InvalidOperationException(
                    $"JavaScript function '{name}' uses the reserved name '{parts[0]}' as its namespace. Read roots, built-in function names and JavaScript globals cannot be namespaces.");
        }
    }

    /// <summary>Installs every function as a non-writable global of <paramref name="engine"/>.</summary>
    public void Install(Engine engine, FeatureOptions options, JavaScriptHostFunctionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(options);
        // The byte built-ins exchange Uint8Arrays, not JSON, so they are installed directly (spec 1247 D3).
        JavaScriptByteFunctions.Install(engine, context.Values);
        if (_globals.Count == 0 && _namespaces.Count == 0)
            return;

        foreach (var declaration in _globals)
        {
            Define(engine, declaration.Name, Function(engine, options, declaration, declaration.Name, context, cancellationToken));
        }

        foreach (var (root, members, libraries) in _namespaces)
        {
            var target = engine.Intrinsics.Object.Construct([]);
            foreach (var (member, declaration) in members)
            {
                target.DefineOwnProperty(member, new PropertyDescriptor(
                    Function(engine, options, declaration, member, context, cancellationToken),
                    writable: false, enumerable: true, configurable: false));
            }

            foreach (var library in libraries)
                Bind(engine, target, library, context);

            target.PreventExtensions();
            Define(engine, root, target);
        }
    }

    /// <summary>
    /// Binds a library's functions into <paramref name="engine"/> from its parsed form (spec 1252 FR-017). A library's
    /// top level holds function declarations only, so this creates the function objects and runs no statement of the
    /// library. Each function is a read-only member of the namespace object; reading one notes that the evaluation
    /// used the library (FR-015).
    /// </summary>
    private static void Bind(Engine engine, ObjectInstance target, JavaScriptLibrary library, JavaScriptHostFunctionContext context)
    {
        if (library.Prepared is not { } prepared)
            return;
        var exports = engine.Evaluate(prepared).AsObject();
        foreach (var name in library.Functions)
        {
            var function = exports.Get(name);
            var getter = new ClrFunction(engine, name, (_, _) =>
            {
                context.Used(library);
                return function;
            });
            target.DefineOwnProperty(name, new GetSetPropertyDescriptor(getter, JsValue.Undefined, enumerable: true, configurable: false));
        }
    }

    private static ClrFunction Function(
        Engine engine,
        FeatureOptions options,
        JavaScriptHostFunctionDeclaration declaration,
        string name,
        JavaScriptHostFunctionContext context,
        CancellationToken cancellationToken) =>
        new(engine, name, (_, arguments) =>
        {
            // Issue #4901: a call reached without running a statement (from a default parameter) meets the stack and
            // depth limits here, so the function's own errors are never thrown deeper than the stack budget.
            JintEvaluationThreads.StackBudgetConstraint.CheckNow(engine);
            // The call is host work: its plumbing, the arguments' JSON and the function's own work are not the script's
            // memory. What can run the script's code (a stringify that falls back to the engine, a variable read) and the
            // value the script gets back are counted.
            using var hostWork = EvaluationLimits.ExcludeHostWork(engine);
            var values = new JsonElement[arguments.Length];
            for (var index = 0; index < arguments.Length; index++)
                values[index] = Argument(engine, options, declaration.Name, index, arguments[index]);
            WarnLossyArguments(engine, declaration.Name, values, context);

            JsonElement result;
            try
            {
                result = declaration.Implementation(new JavaScriptHostFunctionCall(values, context.Variables, cancellationToken));
            }
            // An engine limit reached inside the function (reading a variable runs the engine) stops the evaluation; a
            // script cannot catch it as the function's error.
            catch (Exception exception) when (exception is not (OperationCanceledException or JintException or OutOfMemoryException) &&
                                              !EvaluationLimits.IsLimit(exception))
            {
                // The script can catch the error and keep it, stack text and all: counted.
                using (EvaluationLimits.CountScriptWork(engine))
                    throw new JavaScriptException(engine.Intrinsics.Error, $"{declaration.Name}: {exception.Message}");
            }

            if (result.ValueKind == JsonValueKind.Undefined)
                return JsValue.Undefined;
            var key = $"{declaration.Name}()[{++context.Calls}]";
            // The result enters through the value bridge, as variables and arguments do: a number JavaScript cannot hold
            // exactly is tracked like any lossy entered number (spec 1228; reported if read, refused if written). The
            // script keeps what it gets: counted.
            using (EvaluationLimits.CountScriptWork(engine))
                return context.Values.Enter(key, result);
        });

    /// <summary>
    /// A number argument that lost precision when it entered JavaScript (spec 1223 FR-028, ADR 0046 V9): the call runs
    /// with the nearest value JavaScript holds, and a warning names the function and the argument path, never a value.
    /// The function does not turn the number into a string. One warning per function and set of paths in an evaluation.
    /// </summary>
    private static void WarnLossyArguments(Engine engine, string function, IReadOnlyList<JsonElement> arguments, JavaScriptHostFunctionContext context)
    {
        var paths = new List<string>();
        for (var index = 0; index < arguments.Count; index++)
            CollectLossy(arguments[index], $"argument {index}", context.Values, paths);
        if (paths.Count == 0)
            return;

        // A warning stays until the evaluation ends and grows with what the script passes: counted, unlike the walk.
        using var scriptWork = EvaluationLimits.CountScriptWork(engine);
        var where = string.Join(", ", paths.Distinct(StringComparer.Ordinal));
        // A member path can name keys of the value: the protected form names the arguments only.
        var roots = string.Join(", ", paths.Select(path => path.Split('.')[0]).Distinct(StringComparer.Ordinal));
        // One warning per function and arguments: calls whose member paths differ under the same arguments would
        // otherwise give the same protected form and log line twice.
        if (context.Warnings.Any(warning => warning.Details is { } details &&
                                            details.TryGetValue("function", out var known) && known == function &&
                                            details.TryGetValue("roots", out var knownRoots) && knownRoots == roots))
            return;
        string Message(string at) =>
            $"JavaScript passed numbers it cannot hold exactly to '{function}' ({at}); the function received the nearest value JavaScript holds. " +
            "Hold such numbers as strings to keep every digit.";
        context.Warnings.Add(new ExecutionWarning(
            JavaScriptValueDiagnostics.PrecisionLossRead,
            Message(where),
            ExecutionWarningSeverity.Warning,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["function"] = function, ["paths"] = where, ["roots"] = roots })
        {
            ProtectedForm = roots == where
                ? null
                : new ExecutionWarning(
                    JavaScriptValueDiagnostics.PrecisionLossRead,
                    Message(roots),
                    ExecutionWarningSeverity.Warning,
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["function"] = function, ["paths"] = roots })
        });
        context.Logger?.LogWarning("{Code}: {Message}", JavaScriptValueDiagnostics.PrecisionLossRead, Message(roots));
    }

    private static void CollectLossy(JsonElement element, string path, IScriptValueEvaluation values, List<string> paths)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number when element.TryGetDouble(out var number) && values.TryFindLoss(number, out _):
                paths.Add(path);
                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    CollectLossy(property.Value, $"{path}.{property.Name}", values, paths);
                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                    CollectLossy(item, $"{path}[{index++}]", values, paths);
                break;
        }
    }

    // A script value maps to JSON as a script result does (FR-011): a Date becomes its ISO text, undefined null.
    private static JsonElement Argument(Engine engine, FeatureOptions options, string function, int index, JsValue value)
    {
        if (value.IsUndefined())
            return JsonSerializer.SerializeToElement<object?>(null, Elsa.Serialization.Core.JsonBaseline.Options);
        try
        {
            // Plain data is serialized in .NET, running no script code: host work. Anything else goes through the engine's
            // JSON.stringify, which can run the script's toJSON or getters: counted.
            string? json;
            using (EvaluationLimits.ExcludeHostWork(engine))
            {
                if (!PlainJson.TryStringify(engine, value, infinity: null, marker: null, out json))
                {
                    using (EvaluationLimits.CountScriptWork(engine))
                        json = JintResultMaterializer.Stringify(engine, value);
                }

                var argument = json is not null
                    ? JintResultMaterializer.ParseResult(json, options)
                    : throw new InvalidOperationException("It has no JSON form (a function or a symbol).");
                // A file the script read arrives without its content (spec 1247 D3), so a stored file shape here was built by
                // the script; passed through a function (deepClone) it would come back as a file the script read.
                if (StoredFiles.ContainsStoredFile(argument))
                    throw new InvalidOperationException(StoredFiles.ScriptBuiltMessage);
                return argument;
            }
        }
        catch (InvalidOperationException exception)
        {
            // The script can catch the error and keep it, stack text and all: counted.
            using (EvaluationLimits.CountScriptWork(engine))
                throw new JavaScriptException(engine.Intrinsics.TypeError,
                    $"{function}: argument {index} is not a JSON value. {exception.Message}");
        }
    }

    // A global the engine already holds read-only cannot be replaced; failing beats a silently missing function. A
    // built-in or a namespace root object is configurable, as the standard globals are, so an expression's own top-level
    // let, const, class or function declaration of the name hides it (spec 1223 FR-027: a warning, not an error) instead of failing as a
    // redeclared global. It stays read-only, so a top-level var of the name, which writes the global, still fails.
    private static void Define(Engine engine, string name, JsValue value)
    {
        if (!engine.Global.DefineOwnProperty(name, new PropertyDescriptor(value, writable: false, enumerable: false, configurable: true)))
            throw new InvalidOperationException($"JavaScript function '{name}' could not be installed: the engine already defines '{name}'.");
    }

    /// <summary>
    /// Whether no host function may use <paramref name="name"/> as its namespace root: a read root, a built-in name, a
    /// global the platform installs (<c>complete</c>, <c>getVariable</c>) or a standard JavaScript global.
    /// </summary>
    internal static bool IsReservedRoot(string name) =>
        JavaScriptBuiltInFunctions.ReadRoots.Contains(name, StringComparer.Ordinal) ||
        JavaScriptBuiltInFunctions.Names.Contains(name) ||
        EngineGlobals.Contains(name) ||
        name.StartsWith("__elsa", StringComparison.Ordinal);

    private static readonly HashSet<string> EngineGlobals = new(StringComparer.Ordinal)
    {
        JavaScriptScriptBuiltIns.Complete, "getVariable", "setVariable", "workflowState",
        "globalThis", "undefined", "NaN", "Infinity", "eval", "isFinite", "isNaN", "parseFloat", "parseInt",
        "decodeURI", "decodeURIComponent", "encodeURI", "encodeURIComponent", "escape", "unescape",
        "String", "Number", "Boolean", "Array", "Object", "Date", "Math", "JSON", "Intl", "Temporal", "RegExp", "Map", "Set",
        "WeakMap", "WeakSet", "WeakRef", "Symbol", "BigInt", "Promise", "Error", "Function", "Proxy", "Reflect",
        "ArrayBuffer", "SharedArrayBuffer", "DataView", "Atomics", "Iterator", "AggregateError", "EvalError", "RangeError",
        "ReferenceError", "SyntaxError", "TypeError", "URIError", "FinalizationRegistry", "DisposableStack",
        "AsyncDisposableStack", "SuppressedError", "Int8Array", "Uint8Array", "Uint8ClampedArray", "Int16Array",
        "Uint16Array", "Int32Array", "Uint32Array", "Float16Array", "Float32Array", "Float64Array", "BigInt64Array",
        "BigUint64Array",
    };

    private static bool IsIdentifier(string value) =>
        value.Length > 0 && (char.IsLetter(value[0]) || value[0] is '_' or '$') &&
        value.Skip(1).All(character => char.IsLetterOrDigit(character) || character is '_' or '$');
}
