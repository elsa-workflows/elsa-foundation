using Elsa.Expressions.JavaScript.Core.Contracts;
using System.Buffers;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.JavaScript.Core.Models;
using Elsa.Expressions.JavaScript.Jint.Contracts;
using Elsa.Expressions.JavaScript.Jint.Options;
using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;
using JintOptions = Jint.Options;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>Builds the closed Jint value world shared by portable expressions and scripts.</summary>
internal static class IsolatedJintEngine
{
    /// <summary>
    /// A fresh engine with the native intrinsics, <c>Date</c>, <c>Intl</c>, <c>Temporal</c> and <c>Math.random</c>
    /// included (spec 1223 FR-004, FR-005), on the host clock in UTC with the invariant culture (FR-002).
    /// </summary>
    public static Engine Create(FeatureOptions configured, CancellationToken cancellationToken, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(configured);
        var options = new JintOptions
        {
            TimeSystem = new JintTimeSystem(timeProvider ?? TimeProvider.System),
            TimeZone = TimeZoneInfo.Utc,
            Culture = CultureInfo.InvariantCulture,
        };
        // Intl and Temporal take their default zone from the Temporal zone provider, not TimeZone: UTC there too.
        options.Temporal.TimeZoneProvider = UtcDefaultTimeZoneProvider.Instance;

        // Issue #4901: the stack and call-depth limits come first, so no other limit fires deeper than the stack budget
        // (see JintEvaluationThreads). JintCallBudget applies this check to calls before default parameters too.
        // Jint's own near-exhaustion guard remains a fallback and must never hop to an unbudgeted pool thread.
        var stackBudget = new JintEvaluationThreads.StackBudgetConstraint(
            configured.MaxRecursionDepth is { } maxRecursionDepth && maxRecursionDepth > 0 ? maxRecursionDepth : null);
        options.Constraint(stackBudget);
        // Enable call statistics for the pre-parameter budget adapter. Total depth is checked there; Jint's
        // per-function limit must never fire independently at an unguarded depth.
        options.LimitRecursion(int.MaxValue);
        options.Constraints.MaxExecutionStackCount = 0;

        // Counted across the script: Jint's own limits restart on every call from .NET back into the engine, which every
        // host function makes. The evaluator starts the count (EvaluationLimits.Start).
        var timeout = configured.ExecutionTimeout is { } interval && interval > TimeSpan.Zero ? interval : (TimeSpan?)null;
        var maxStatements = configured.MaxStatements is { } statements && statements > 0 ? statements : (int?)null;
        // The memory limit is always on, set by a profile rather than a free number (issue #5818).
        options.Constraint(new EvaluationLimits(timeout, maxStatements, MemoryBudget.Bytes(configured.MaxMemoryProfile)));
        if (configured.MaxArrayLength is { } maxArrayLength && maxArrayLength > 0)
            options.Constraints.MaxArraySize = maxArrayLength;
        if (cancellationToken.CanBeCanceled)
            options.CancellationToken(cancellationToken);

        var engine = new Engine(options);
        stackBudget.Attach(engine);
        JintResultMaterializer.Initialize(engine);
        DefaultIntlToUtc(engine);
        return engine;
    }

    /// <summary>
    /// Jint's <c>Intl.DateTimeFormat</c> formats in the host's local zone when no <c>timeZone</c> is given, whatever the
    /// engine's zone. Every expression evaluates in UTC with no ambient zone (spec 1223 FR-002, FR-023), so the
    /// constructor defaults <c>timeZone</c> to <c>UTC</c>; an explicit zone is kept. Installed before user code runs.
    /// </summary>
    private static void DefaultIntlToUtc(Engine engine) => engine.Execute(IntlUtcDefault);

    // Parsed once: every evaluation's engine runs the same wrapper.
    private static readonly Prepared<Acornima.Ast.Script> IntlUtcDefault = Engine.PrepareScript(
        "(function () {" +
        " var Native = Intl.DateTimeFormat;" +
        " function withUtc(options) {" +
        "  if (options === undefined) return { timeZone: 'UTC' };" +
        "  if (options === null) return options;" +
        "  var o = Object(options); return o.timeZone === undefined ? Object.assign({}, o, { timeZone: 'UTC' }) : options;" +
        " }" +
        " function DateTimeFormat(locales, options) { return new Native(locales, withUtc(options)); }" +
        " DateTimeFormat.prototype = Native.prototype;" +
        " Object.defineProperty(DateTimeFormat, 'supportedLocalesOf', { value: Native.supportedLocalesOf, writable: true, configurable: true });" +
        " Object.defineProperty(Native.prototype, 'constructor', { value: DateTimeFormat, writable: true, configurable: true });" +
        " Object.defineProperty(Intl, 'DateTimeFormat', { value: DateTimeFormat, writable: true, configurable: true, enumerable: false });" +
        "})();");

    /// <summary>
    /// Installs <c>args</c>: the declared parameters, entered through the value bridge as plain, changeable values (spec
    /// 1228 FR-001). Changing <c>args</c> is local to the evaluation: they are inputs, not variables, so a change is never
    /// a write. The <c>args</c> global itself cannot be replaced.
    /// </summary>
    public static void SetArgs(
        Engine engine,
        IScriptValueEvaluation values,
        IReadOnlyDictionary<string, JsonElement> parameters,
        FeatureOptions configured)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(configured);
        ValidateInput(parameters, configured);
        SetArgsCore(
            engine,
            values,
            parameters
                .OrderBy(item => item.Key, StringComparer.Ordinal)
                .Select(item => (item.Key, item.Value)));
    }

    public static void SetArgs(
        Engine engine,
        IScriptValueEvaluation values,
        JsonElement arguments,
        FeatureOptions configured)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(configured);
        if (arguments.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("JavaScript script arguments must be a JSON object.");
        ValidateInput(arguments, configured);
        SetArgsCore(
            engine,
            values,
            arguments
                .EnumerateObject()
                .OrderBy(property => property.Name, StringComparer.Ordinal)
                .Select(property => (property.Name, property.Value)));
    }

    private static void SetArgsCore(
        Engine engine,
        IScriptValueEvaluation values,
        IEnumerable<(string Name, JsonElement Value)> parameters)
    {
        var args = engine.Intrinsics.Object.Construct([]);
        foreach (var parameter in parameters)
        {
            args.DefineOwnProperty(
                parameter.Name,
                new PropertyDescriptor(values.Enter(ValuePaths.Member("args", parameter.Name), parameter.Value), writable: true, enumerable: true, configurable: true));
        }

        engine.Global.DefineOwnProperty("args", new PropertyDescriptor(args, writable: false, enumerable: true, configurable: false));
    }

    /// <summary>
    /// Installs the <c>variables</c> root and <c>getVariable</c> (spec 1222 FR-003, FR-008, ADR 0089). Names publish
    /// pinned read their pinned value; on an expression with a computed or opaque read, any other name goes through the
    /// host's <paramref name="reader"/>, which records the read. A value enters through the value bridge the first time it
    /// is read, as a plain, changeable value (spec 1228 FR-001), and every read path to one variable returns that same
    /// JavaScript value within the evaluation (FR-003, spec 1222 FR-034). An assignment to <c>variables.x</c> or
    /// <c>variables[name]</c> is recorded, and later reads see it. The returned handle reports, after the run, what the
    /// script changed. An unset declared variable reads JSON <c>null</c> (spec 1222 FR-006); a computed name that matches
    /// nothing reads <c>undefined</c> (FR-011); a refused read throws, and the host has already recorded the refusal, so
    /// catching it does not hide it (FR-017a). No generated <c>get&lt;Name&gt;()</c> accessor is installed (ADR 0089
    /// decision 6). With no pinned read and no reader nothing is installed, so an expression that reads no variable sees
    /// no <c>variables</c> surface, and <see langword="null"/> is returned.
    /// </summary>
    public static ScriptVariables? SetVariables(
        Engine engine,
        IScriptValueEvaluation values,
        IReadOnlyDictionary<string, JsonElement> pinned,
        IExpressionVariableReader? reader,
        FeatureOptions configured)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(pinned);
        ArgumentNullException.ThrowIfNull(configured);
        if (pinned.Count == 0 && reader is null)
            return null;
        ValidateInput(pinned, configured);

        var variables = new ScriptVariables(values);
        // A loop's item or index is read-only to a script (spec 1231 FR-006): it enters frozen, all the way down, so a
        // change throws where the script makes it. The freezing function is taken before the script runs.
        var session = reader as IScriptVariableSession;
        var freeze = session is null
            ? null
            : engine.Evaluate(
                "(function (freezeOne, isFrozen, keys) { return function deep(o) {" +
                " if (o !== null && typeof o === 'object' && !isFrozen(o)) { freezeOne(o); var k = keys(o); for (var i = 0; i < k.length; i++) deep(o[k[i]]); }" +
                " return o; }; })(Object.freeze, Object.isFrozen, Object.keys)");
        // Every value the script has been handed, pinned or looked up: the input limits apply to them together.
        var loaded = new Dictionary<string, JsonElement>(pinned, StringComparer.Ordinal);

        JsValue Read(string name)
        {
            if (variables.TryGet(name, out var known))
            {
                if (variables.WasAssigned(name)) session?.ObservePendingRead(name);
                return known;
            }
            if (pinned.TryGetValue(name, out var element))
                return variables.Enter(name, element);
            // A name that only an engine probe asks for (JSON.stringify asks for toJSON, string conversion for toString
            // and valueOf, await for then) is not looked up when no variable has it: the engine cannot tell its own
            // probe from a script's, so such a name reads undefined unrecorded on every path. A variable that has the
            // name is a candidate, and reading it is recorded as usual.
            if (reader is null || (EngineProbes.Contains(name) && !reader.CandidateNames.Contains(name, StringComparer.Ordinal)))
                return JsValue.Undefined;

            var read = reader.Read(name);
            switch (read.Outcome)
            {
                case ExpressionVariableReadOutcome.Present:
                    loaded[name] = read.Value;
                    ValidateInput(loaded, configured);
                    var entered = variables.Enter(name, read.Value);
                    if (freeze is not null && session!.IsReadOnly(name))
                        engine.Invoke(freeze, entered);
                    return entered;
                case ExpressionVariableReadOutcome.Refused:
                    throw new JavaScriptException(engine.Intrinsics.Error, read.Refusal);
                default:
                    variables.Missing(name);
                    return JsValue.Undefined;
            }
        }

        JsValue Assign(string name, JsValue value)
        {
            if (session is not null && session.IsReadOnly(name))
                throw new JavaScriptException(engine.Intrinsics.TypeError, $"Variable '{name}' is a loop item or index and is read-only.");
            variables.Assign(name, value);
            return JsValue.Undefined;
        }

        // A null-prototype target: inherited members such as toString are not variables. Every pinned name and every
        // candidate is an own, enumerable accessor, so enumerating or spreading `variables` sees them; reading one goes
        // through Read, so it enters once and is recorded.
        var target = engine.Evaluate("Object.create(null)").AsObject();
        var names = pinned.Keys.Order(StringComparer.Ordinal).Concat(reader?.CandidateNames ?? []);
        foreach (var name in names)
        {
            if (target.HasOwnProperty(name))
                continue;
            var captured = name;
            variables.Declare(captured);
            var getter = new ClrFunction(engine, "get " + captured, (_, _) => Read(captured));
            var setter = new ClrFunction(engine, "set " + captured, (_, arguments) => Assign(captured, arguments.At(0)));
            target.DefineOwnProperty(captured, new GetSetPropertyDescriptor(getter, setter, enumerable: true, configurable: false));
        }

        target.PreventExtensions();
        // A name that is not an own property is still looked up, so the missing read is recorded with its warning, and
        // an assignment to it is recorded as a change. The engine's own probes (JSON.stringify asks for toJSON, string
        // conversion for toString and valueOf, await for then) are not reads a script made, so they read undefined
        // unrecorded.
        var miss = new ClrFunction(engine, "miss", (_, arguments) => Read(arguments.At(0).AsString()));
        var assign = new ClrFunction(engine, "assign", (_, arguments) => Assign(arguments.At(0).AsString(), arguments.At(1)));
        var factory = engine.Evaluate(
            "(function (target, miss, assign) {" +
            " var has = Function.prototype.call.bind(Object.prototype.hasOwnProperty); var get = Reflect.get; var set = Reflect.set;" +
            " return new Proxy(target, {" +
            "  get: function (t, p, r) { return typeof p === 'string' && !has(t, p) ? miss(p) : get(t, p, r); }," +
            "  set: function (t, p, v, r) { if (typeof p === 'string' && !has(t, p)) { assign(p, v); return true; } return set(t, p, v, r); }" +
            " });" +
            " })");
        var root = engine.Invoke(factory, target, miss, assign);

        engine.Global.DefineOwnProperty("variables", new PropertyDescriptor(root, writable: false, enumerable: true, configurable: false));

        var getVariable = new ClrFunction(engine, "getVariable", (_, callArguments) =>
            callArguments.Length >= 1 && callArguments[0].IsString()
                ? Read(callArguments[0].AsString())
                : JsValue.Undefined);
        engine.Global.DefineOwnProperty("getVariable", new PropertyDescriptor(getVariable, writable: false, enumerable: false, configurable: false));

        // A script body writes through its session: setVariable('x', v) assigns x as a whole, as variables.x = v does
        // (spec 1231 FR-005). Input expressions only read, so they get no setVariable. There are no generated
        // set<Name>() accessors (FR-021).
        if (session is not null)
        {
            var setVariable = new ClrFunction(engine, "setVariable", (_, callArguments) =>
                callArguments.Length >= 1 && callArguments[0].IsString()
                    ? Assign(callArguments[0].AsString(), callArguments.At(1))
                    : throw new JavaScriptException(engine.Intrinsics.TypeError, "setVariable(name, value) takes the variable's name as a string."));
            engine.Global.DefineOwnProperty("setVariable", new PropertyDescriptor(setVariable, writable: false, enumerable: false, configurable: false));
        }

        return variables;
    }

    /// <summary>The variables one evaluation read or assigned, and what it did to each.</summary>
    internal sealed class ScriptVariables(IScriptValueEvaluation values)
    {
        private readonly Dictionary<string, JsValue> _current = new(StringComparer.Ordinal);
        private readonly HashSet<string> _assigned = new(StringComparer.Ordinal);
        private readonly List<string> _order = [];
        private readonly HashSet<string> _declared = new(StringComparer.Ordinal);

        /// <summary>A name the evaluation can name: pinned, or a candidate of its lookup.</summary>
        public void Declare(string name) => _declared.Add(name);

        /// <summary>Whether a name is declared; any other name the script computed, possibly from a value.</summary>
        public bool IsDeclared(string name) => _declared.Contains(name);

        public bool TryGet(string name, out JsValue value) => _current.TryGetValue(name, out value!);

        public JsValue Enter(string name, JsonElement element)
        {
            var value = values.Enter(Key(name), element);
            Remember(name, value);
            return value;
        }

        public void Missing(string name) => Remember(name, JsValue.Undefined);

        public void Assign(string name, JsValue value)
        {
            Remember(name, value);
            _assigned.Add(name);
        }

        /// <summary>
        /// One change per variable read or assigned, for a script body that writes them: a value the script made
        /// unserializable or grew past the JSON limits fails the evaluation with that error, so nothing is written.
        /// </summary>
        public IReadOnlyList<(string Name, ScriptValueChange Change)> Collect() =>
            _order.Select(name => (name, values.Collect(Key(name), _current[name], _assigned.Contains(name)))).ToArray();

        /// <summary>
        /// One change per variable read or assigned, for an input expression, which refuses any change: a value the script
        /// made unserializable or grew past the JSON limits is reported as changed as a whole.
        /// </summary>
        public IReadOnlyList<(string Name, ScriptValueChange Change)> CollectForRefusal() =>
            _order.Select(name => (name, CollectOne(name))).ToArray();

        /// <summary>Whether the script assigned the variable itself (<c>variables.x = v</c>), rather than only changing what it read.</summary>
        public bool WasAssigned(string name) => _assigned.Contains(name);

        /// <summary>During the run, the change the script has made to a variable so far, as it would be collected now.</summary>
        public ScriptValueChange Preview(string name) => values.Preview(Key(name), _current[name], _assigned.Contains(name));

        // A value the script made unserializable (a cycle, a BigInt) or grew past the JSON limits (depth, size) was
        // changed: it is reported as changed as a whole, so an input expression fails with its write diagnostic rather
        // than the engine's or the parser's error (spec 1228 FR-006a). The catch covers only the bridge's Collect, where an
        // InvalidOperationException is the materializer's limit or not-persistable error for this value.
        private ScriptValueChange CollectOne(string name)
        {
            try
            {
                return values.Collect(Key(name), _current[name], _assigned.Contains(name));
            }
            catch (Exception exception) when (exception is JavaScriptException or System.Text.Json.JsonException or InvalidOperationException)
            {
                return new ScriptValueChange(Key(name), ScriptValueChangeKind.WholeAssignment, null, [Key(name)], []);
            }
        }

        public static string Key(string name) => ValuePaths.Member("variables", name);

        private void Remember(string name, JsValue value)
        {
            if (!_current.ContainsKey(name))
                _order.Add(name);
            _current[name] = value;
        }
    }

    private static readonly HashSet<string> EngineProbes = new(StringComparer.Ordinal)
    {
        "toJSON", "toString", "valueOf", "toLocaleString", "then", "constructor"
    };

    private static void ValidateInput(
        IReadOnlyDictionary<string, JsonElement> parameters,
        FeatureOptions configured)
    {
        ValidateInputOptions(configured);

        var nodeCount = 0;
        foreach (var parameter in parameters.OrderBy(item => item.Key, StringComparer.Ordinal))
            nodeCount = ValidateInputTree(parameter.Value, configured, depth: 1, nodeCount);

        ValidateInputBytes(configured, writer =>
        {
            writer.WriteStartObject();
            foreach (var parameter in parameters.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                writer.WritePropertyName(parameter.Key);
                // What the script receives: a stored file's bytes never enter it (spec 1247 D3).
                StoredFiles.WriteProjected(parameter.Value, writer);
            }

            writer.WriteEndObject();
        });
    }

    private static void ValidateInput(JsonElement arguments, FeatureOptions configured)
    {
        ValidateInputOptions(configured);
        _ = ValidateInputTree(arguments, configured, depth: 0, nodeCount: -1);
        ValidateInputBytes(configured, writer => StoredFiles.WriteProjected(arguments, writer));
    }

    private static void ValidateInputOptions(FeatureOptions configured)
    {
        ValidatePositive(configured.MaxInputBytes, nameof(configured.MaxInputBytes));
        ValidatePositive(configured.MaxInputDepth, nameof(configured.MaxInputDepth));
        ValidatePositive(configured.MaxInputNodes, nameof(configured.MaxInputNodes));
    }

    private static void ValidateInputBytes(FeatureOptions configured, Action<Utf8JsonWriter> write)
    {
        var countingBuffer = new BoundedJsonBufferWriter(configured.MaxInputBytes);
        using var writer = new Utf8JsonWriter(
            countingBuffer,
            new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        write(writer);
        writer.Flush();
    }

    private static int ValidateInputTree(
        JsonElement element,
        FeatureOptions configured,
        int depth,
        int nodeCount)
    {
        if (depth > configured.MaxInputDepth)
        {
            throw new InvalidOperationException(
                $"A JavaScript parameter exceeds the configured JSON depth limit of {configured.MaxInputDepth}.");
        }

        nodeCount++;
        if (nodeCount > configured.MaxInputNodes)
        {
            throw new InvalidOperationException(
                $"JavaScript parameters exceed the configured aggregate limit of {configured.MaxInputNodes} nodes.");
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    nodeCount = ValidateInputTree(property.Value, configured, depth + 1, nodeCount);
                break;
            case JsonValueKind.Array:
                if (configured.MaxArrayLength is { } maxArrayLength &&
                    maxArrayLength > 0 &&
                    element.GetArrayLength() > maxArrayLength)
                {
                    throw new InvalidOperationException(
                        $"A JavaScript parameter array exceeds the configured limit of {maxArrayLength} items.");
                }

                foreach (var item in element.EnumerateArray())
                    nodeCount = ValidateInputTree(item, configured, depth + 1, nodeCount);
                break;
        }

        return nodeCount;
    }

    private static void ValidatePositive(int value, string name)
    {
        if (value <= 0)
            throw new InvalidOperationException($"JavaScript sandbox option '{name}' must be greater than zero.");
    }

    /// <summary>
    /// Gives <see cref="Utf8JsonWriter"/> bounded scratch space without retaining serialized bytes. Scratch
    /// allocation never exceeds the configured budget (or the writer's small minimum buffer), while
    /// <see cref="Advance"/> enforces the aggregate serialized-byte limit.
    /// </summary>
    private sealed class BoundedJsonBufferWriter(int maxBytes) : IBufferWriter<byte>
    {
        private const int DefaultBufferSize = 4096;
        private byte[] _buffer = new byte[Math.Min(maxBytes, DefaultBufferSize)];
        private int _written;

        public void Advance(int count)
        {
            if (count < 0 || count > _buffer.Length)
                throw new ArgumentOutOfRangeException(nameof(count));
            if (_written > maxBytes - count)
                throw NewLimitException();
            _written += count;
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return _buffer;
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return _buffer;
        }

        private void EnsureCapacity(int sizeHint)
        {
            if (sizeHint < 0)
                throw new ArgumentOutOfRangeException(nameof(sizeHint));

            var required = Math.Max(sizeHint, 1);
            // Utf8JsonWriter asks for a minimum-sized scratch buffer (currently 256 bytes) even when a
            // much smaller payload limit is configured. Permit bounded scratch space, while Advance
            // remains the authority for the aggregate byte budget.
            var maxScratchBytes = Math.Max(maxBytes, DefaultBufferSize);
            if (required > maxScratchBytes)
                throw NewLimitException();
            if (_buffer.Length < required)
                _buffer = new byte[required];
        }

        private InvalidOperationException NewLimitException() =>
            new($"JavaScript parameters exceed the configured aggregate limit of {maxBytes} bytes.");
    }
}
