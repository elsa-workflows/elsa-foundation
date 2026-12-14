using System.Runtime.CompilerServices;
using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Elsa.Docs.Reference;

/// <summary>How the kernel treats one input an author binds, by the key the workflow's JSON uses.</summary>
/// <param name="Refused">The default host refuses a value on it.</param>
/// <param name="Ignored">The kernel accepts the input and drops it: its activity has no such input.</param>
/// <param name="Default">What the kernel uses when the node leaves the input out; null for nothing.</param>
/// <param name="Condition">When <paramref name="Default"/> applies only while another input is set: that input's key.</param>
/// <param name="Notable">The default is the host's or the activity's own choice, not merely the empty value of its type.</param>
internal sealed record KernelInput(bool Refused, bool Ignored, string? Default, string? Condition, bool Notable);

/// <summary>An authored input as the catalog declares it: its key, its property, and the default the catalog declares.</summary>
internal sealed record AuthoredInput(string Key, string Property, JsonNode? DeclaredDefault, string? DeclaredDefaultText);

/// <summary>How the kernel treats one output an author reads.</summary>
/// <param name="Refused">The default host refuses the read.</param>
/// <param name="Members">When only some members of the output can be read: those members.</param>
internal sealed record KernelOutput(bool Refused, IReadOnlyList<string>? Members);

/// <summary>An input of the kernel's activity that no authored input reaches: the host sets it, or leaves its default.</summary>
internal sealed record HostInput(string Name, string? Value, bool SetByHost);

/// <summary>A background activity's timeout, as the kernel's <c>[Background]</c> declares it.</summary>
internal sealed record KernelBackground(string? TimeoutInputKey, long DefaultTimeoutMilliseconds, string? TimeoutOutcome, TimeSpan MaxTimeout);

/// <summary>Everything the kernel defines for one activity the default host runs or refuses.</summary>
internal sealed record KernelActivity(
    string Kind,
    bool Refused,
    string Runs,
    IReadOnlyDictionary<string, KernelInput> Inputs,
    IReadOnlyList<HostInput> HostInputs,
    IReadOnlyDictionary<string, KernelOutput> Outputs,
    bool? WholeResultReadable,
    IReadOnlyList<string> Outcomes,
    IReadOnlyList<string> OutcomeNotes,
    KernelBackground? Background,
    IReadOnlyList<string>? OnlyOutcomes = null);

/// <summary>
/// Reads the workflow kernel's own definition of each activity: the Native activity classes the default host runs
/// (<c>Kernel.Native.NativeActivityCatalog</c>), the host's mapping of authored inputs and results onto them
/// (<c>NativeActivityShape</c>), its check of installed .NET activities (<c>RegisteredLeafInvocation.Refusal</c>), and the
/// activities a module declares unavailable on the default host (<c>RuntimeActivityRegistration.Unavailable</c> or
/// <c>Availability</c> against <c>KernelHostCapabilities.All</c>), read from each module feature's registrations.
/// The shape table and the installed-activity check are internal to the kernel host, so they are read by reflection.
/// When they move or change shape the generator fails and names what it could not find.
/// </summary>
internal sealed class KernelRules
{
    public const string NativeKind = "native";
    public const string InstalledKind = "installed";
    public const string IntrinsicKind = "intrinsic";

    private const string KernelAssembly = "Elsa.Workflows.Runtime.KernelHost";
    private const string ShapeTypeName = "Elsa.Workflows.Runtime.KernelHost.NativeActivityShape";
    private const string InstalledTypeName = "Elsa.Workflows.Runtime.KernelHost.RegisteredLeafInvocation";
    private const string WholeResult = "$result";
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic;

    private readonly MethodInfo _shapeFor;
    private readonly MethodInfo _ruleFor;
    private readonly MethodInfo _installedRefusal;
    private readonly IReadOnlySet<Type> _declaredUnavailable;

    private KernelRules(MethodInfo shapeFor, MethodInfo ruleFor, MethodInfo installedRefusal, IReadOnlySet<Type> declaredUnavailable)
    {
        _shapeFor = shapeFor;
        _ruleFor = ruleFor;
        _installedRefusal = installedRefusal;
        _declaredUnavailable = declaredUnavailable;
    }

    /// <summary>Every activity type key the kernel runs natively, and every engine step it applies.</summary>
    public static IReadOnlyCollection<string> NativeKeys => Kernel.Native.NativeActivityCatalog.Supported.Keys.ToArray();
    public static IReadOnlyCollection<string> IntrinsicKeys => Kernel.Native.NativeActivityCatalog.Intrinsics.Keys.ToArray();

    public static KernelRules Load()
    {
        var assembly = typeof(Elsa.Workflows.Runtime.KernelHost.KernelHostCapabilities).Assembly;
        if (assembly.GetName().Name != KernelAssembly)
            throw Missing($"the assembly {KernelAssembly} (KernelHostCapabilities is now in {assembly.GetName().Name})");

        var shape = assembly.GetType(ShapeTypeName) ?? throw Missing(ShapeTypeName);
        var shapeFor = shape.GetMethod("For", Any | BindingFlags.Static, [typeof(Type)]) ?? throw Missing($"{ShapeTypeName}.For(Type)");
        var ruleFor = shape.GetMethod("RuleFor", Any | BindingFlags.Instance, [typeof(string)]) ?? throw Missing($"{ShapeTypeName}.RuleFor(string)");
        var installed = assembly.GetType(InstalledTypeName) ?? throw Missing(InstalledTypeName);
        var refusal = installed.GetMethod("Refusal", Any | BindingFlags.Static, [typeof(Type)]) ?? throw Missing($"{InstalledTypeName}.Refusal(Type)");
        return new KernelRules(shapeFor, ruleFor, refusal, DeclaredUnavailable());
    }

    /// <summary>The kernel's definition of a CLR activity, by its type key and the keys of its authored inputs and outputs.</summary>
    public KernelActivity Describe(string key, Type clrType, IReadOnlyList<AuthoredInput> inputs, IReadOnlyList<string> outputs, bool hasResult)
    {
        if (Kernel.Native.NativeActivityCatalog.Supported.TryGetValue(key, out var native))
            return DescribeNative(native, inputs, outputs, hasResult);

        var refused = Invoke(_installedRefusal, null, clrType) is string || _declaredUnavailable.Contains(clrType);
        var defaults = refused ? new Dictionary<string, string?>() : InstalledDefaults(clrType, inputs);
        // A registered activity that declares [Background] runs as a background job, as a Native one does (#6897).
        var background = refused ? null : clrType.GetCustomAttribute<Kernel.Native.BackgroundAttribute>();
        var timeoutKey = background?.TimeoutInput is { } timeoutInput
            ? inputs.FirstOrDefault(input => string.Equals(input.Key, timeoutInput, StringComparison.OrdinalIgnoreCase))?.Key ?? timeoutInput
            : null;
        return new KernelActivity(
            InstalledKind,
            refused,
            refused ? "Not run by the default host" : background is not null ? Runs(clrType, background) : "Within the workflow's turn",
            // The kernel runs the class itself, so the default it declares is the one; else the value its property starts with.
            inputs.ToDictionary(input => input.Key, input =>
            {
                var value = input.DeclaredDefaultText ?? defaults.GetValueOrDefault(input.Key);
                return new KernelInput(false, false, value, null, value is not null);
            }, StringComparer.Ordinal),
            [],
            outputs.ToDictionary(output => output, _ => new KernelOutput(false, null), StringComparer.Ordinal),
            hasResult ? true : null,
            [],
            [],
            background is null ? null : new KernelBackground(timeoutKey, background.DefaultTimeoutMilliseconds, background.TimeoutOutcome, Kernel.Native.ActivityTimeouts.MaxTimeout));
    }

    /// <summary>Whether the kernel applies the engine step with this key.</summary>
    public static bool RunsIntrinsic(string key) => Kernel.Native.NativeActivityCatalog.Intrinsics.ContainsKey(key);

    private KernelActivity DescribeNative(Type native, IReadOnlyList<AuthoredInput> inputs, IReadOnlyList<string> outputs, bool hasResult)
    {
        var shape = Invoke(_shapeFor, null, native)!;
        var instance = CreateNative(native);
        var nativeInputs = native.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.IsDefined(typeof(Kernel.Native.InputAttribute), inherit: true))
            .ToDictionary(property => property.Name, StringComparer.OrdinalIgnoreCase);
        var absent = AbsentDefaults(shape);
        var background = native.GetCustomAttribute<Kernel.Native.BackgroundAttribute>();
        var authoredKeys = inputs.Select(input => input.Key).ToArray();

        // Each authored input: the Native input it reaches, or refused.
        var targets = new Dictionary<string, string?>(StringComparer.Ordinal);
        var result = new Dictionary<string, KernelInput>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            var inputKey = input.Key;
            var rule = Invoke(_ruleFor, shape, inputKey);
            var ruleKind = rule?.GetType().Name;
            var target = ruleKind is "Pass" or "Literal" ? (string)Read(rule!, "Native")! : null;
            var refused = rule is null || ruleKind == "Unmodelled" && !string.IsNullOrEmpty((string?)Read(rule, "Reason"));
            var ignored = !refused && ruleKind == "Unmodelled";
            targets[inputKey] = target;

            KernelInput verdict = new(refused, ignored, null, null, false);
            if (target is not null)
            {
                var property = nativeInputs.GetValueOrDefault(target);
                // A default the catalog fills in that reaches the kernel as the value the host would bind means the same:
                // the page shows it as authored.
                if (AbsentDefault(absent, target, authoredKeys) is { } fromHost)
                    verdict = fromHost.Condition is null && SameAsDeclared(input, rule!, ruleKind, fromHost.Raw)
                        ? verdict with { Default = input.DeclaredDefaultText, Notable = false }
                        : verdict with { Default = fromHost.Value, Condition = fromHost.Condition, Notable = true };
                else if (BackgroundDefault(background, target) is { } timeout)
                    verdict = DeclaredMilliseconds(input) == background!.DefaultTimeoutMilliseconds
                        ? verdict with { Default = input.DeclaredDefaultText, Notable = false }
                        : verdict with { Default = timeout, Notable = true };
                else if (ruleKind == "Literal")
                {
                    // A literal-only input reaches the kernel converted to another unit or shape. When the catalog's default
                    // converts to the value the kernel starts with, both mean the same, and the page shows it as authored.
                    var start = property?.GetValue(instance);
                    var convert = (Func<JsonNode?, JsonNode?>)Read(rule!, "Convert")!;
                    if (input.DeclaredDefault is { } declared && convert(declared.DeepClone()) is { } converted && start is not null &&
                        JsonNode.DeepEquals(converted, JsonSerializer.SerializeToNode(start)))
                        verdict = verdict with { Default = input.DeclaredDefaultText, Notable = false };
                    else if (NativeDefault(instance, property, literal: true) is { } value)
                        verdict = verdict with { Default = value, Notable = true };
                }
                else if (NativeDefault(instance, property, literal: false) is { } value)
                    verdict = verdict with { Default = value, Notable = !IsTypeDefault(instance, property!) };
            }

            result[inputKey] = verdict;
        }

        // The Native inputs no authored input reaches.
        var markers = ((IDictionary)Read(shape, "BoundMarkers")!).Values.Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reached = targets.Values.OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hostInputs = nativeInputs.Values
            .Where(property => !reached.Contains(property.Name))
            .OrderBy(property => property.MetadataToken)
            .Select(property =>
            {
                var always = absent.FirstOrDefault(entry => string.Equals(entry.Native, property.Name, StringComparison.OrdinalIgnoreCase) && entry.Applies(_ => false));
                var setByHost = markers.Contains(property.Name) || always is not null;
                var value = always is not null ? Text(always.Value) : NativeDefault(instance, property, literal: false);
                return new HostInput(property.Name, MappedFrom(native, property.Name) ?? (value is null ? null : $"`{value}`"), setByHost);
            })
            .ToArray();

        // Each authored output: whether, and how much of it, the host lets a workflow read.
        var results = (IDictionary)Read(shape, "Results")!;
        var outputVerdicts = outputs.ToDictionary(output => output, output =>
        {
            if (!results.Contains(output))
                return new KernelOutput(true, null);
            var projection = results[output]!;
            if (Read(projection, "Refused") is string)
                return new KernelOutput(true, null);
            var members = Read(projection, "Members") is IDictionary allowed ? allowed.Keys.Cast<string>().ToArray() : null;
            return Read(projection, "Path") is null && members is null ? new KernelOutput(true, null) : new KernelOutput(false, members);
        }, StringComparer.Ordinal);
        bool? whole = hasResult ? results.Contains(WholeResult) && Read(results[WholeResult]!, "Path") is not null : null;

        var outcomes = native.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field is { IsLiteral: true } && field.FieldType == typeof(string) && (field.Name == "Outcome" || field.Name.EndsWith("Outcome", StringComparison.Ordinal)))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToList();
        if (background?.TimeoutOutcome is { } timeoutOutcome && !outcomes.Contains(timeoutOutcome))
            outcomes.Add(timeoutOutcome);

        var timeoutKey = background?.TimeoutInput is { } timeoutInput
            ? targets.FirstOrDefault(pair => string.Equals(pair.Value, timeoutInput, StringComparison.OrdinalIgnoreCase)).Key
            : null;

        return new KernelActivity(
            NativeKind,
            false,
            Runs(native, background),
            result,
            hostInputs,
            outputVerdicts,
            whole,
            outcomes,
            OutcomeNotes(native),
            background is null ? null : new KernelBackground(timeoutKey, background.DefaultTimeoutMilliseconds, background.TimeoutOutcome, Kernel.Native.ActivityTimeouts.MaxTimeout),
            OnlyOutcomes(native));
    }

    /// <summary>
    /// The activity types a module registers as unavailable on the default host. Each module feature in a loaded Elsa
    /// assembly registers its services into an empty collection; a <see cref="Elsa.Activities.Runtime.Core.Models.RuntimeActivityRegistration"/>
    /// whose <c>Unavailable</c> gives a reason, or whose <c>Availability</c> gives one for the default host's capabilities,
    /// marks its activity refused, as the kernel's publication check does.
    /// </summary>
    private static IReadOnlySet<Type> DeclaredUnavailable()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "Elsa.*.dll"))
        {
            Type[] types;
            try { types = Assembly.LoadFrom(file).GetTypes(); }
            catch (BadImageFormatException) { continue; }
            catch (ReflectionTypeLoadException error) { types = error.Types.OfType<Type>().ToArray(); }

            foreach (var type in types)
            {
                if (type is not { IsClass: true, IsAbstract: false } || type.ContainsGenericParameters || type.GetConstructor(Type.EmptyTypes) is null)
                    continue;
                if (!type.GetInterfaces().Any(contract => contract.Name == "IShellFeature"))
                    continue;
                var configure = type.GetMethod("ConfigureServices", BindingFlags.Public | BindingFlags.Instance, [typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection)]);
                if (configure is null)
                    continue;
                // A feature that needs more than an empty collection to register cannot declare a refusal this way.
                try { configure.Invoke(Activator.CreateInstance(type), [services]); }
                catch (TargetInvocationException) { }
            }
        }

        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(
            new Microsoft.Extensions.DependencyInjection.ServiceCollection());
        // A capability that comes from selecting a module (Decisions) counts as present: a page documents an activity whose
        // module is installed.
        var capabilities = Elsa.Workflows.Runtime.KernelHost.KernelHostCapabilities.All with { Decisions = true };
        return services
            .Select(descriptor => descriptor.ImplementationInstance)
            .OfType<Elsa.Activities.Runtime.Core.Models.RuntimeActivityRegistration>()
            .Where(registration => registration.Unavailable?.Invoke(provider) is not null || registration.Availability?.Invoke(capabilities) is not null)
            .Select(registration => registration.ActivityType)
            .ToHashSet();
    }

    private static string Runs(Type native, Kernel.Native.BackgroundAttribute? background)
    {
        if (background is not null)
            return "As a background job. Meanwhile, the run can still receive a cancel or a timer";
        if (native.IsDefined(typeof(Kernel.Native.TimerWaitAttribute), inherit: false))
            return "Waits for a timer of the run";
        if (IsSubclassOfGeneric(native, typeof(Kernel.Native.StatefulActivity<,,>)))
            return "Waits until what it waits for arrives";
        if (typeof(Kernel.Native.CompositeActivity).IsAssignableFrom(native))
            return "Runs its child activities";
        return "Within the workflow's turn";
    }

    // Outcomes the kernel decides in code rather than declares. Each is tied to the members that implement it, so the
    // generator fails when they change instead of describing behaviour the kernel no longer has.
    /// <summary>
    /// The only outcomes the kernel can select, where the design catalog lists more. Dispatch Workflow ends on Dispatched,
    /// or, when it waits, on Completed or on the child's end status; a start that fails faults the step.
    /// </summary>
    private static IReadOnlyList<string>? OnlyOutcomes(Type native)
    {
        if (native != typeof(Kernel.Native.DispatchWorkflow))
            return null;
        string Constant(string name) => (string?)typeof(Kernel.Native.DispatchResult).GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetRawConstantValue()
            ?? throw Missing($"Kernel.Native.DispatchResult.{name}, which the reference reads as one of Dispatch Workflow's outcomes");
        var ends = Enum.GetNames<Kernel.Foundation.Contracts.ActorStatus>()
            .Where(status => status is not (nameof(Kernel.Foundation.Contracts.ActorStatus.Running) or nameof(Kernel.Foundation.Contracts.ActorStatus.Finished)));
        return [Constant("Dispatched"), Constant("Completed"), .. ends];
    }

    private static IReadOnlyList<string> OutcomeNotes(Type native)
    {
        if (native != typeof(Kernel.Native.Switch))
            return [];

        var caseSlot = native.GetMethod("CaseSlot", BindingFlags.Public | BindingFlags.Static, [typeof(string)]);
        var matchAny = native.GetField("MatchAny", BindingFlags.Public | BindingFlags.Static);
        if (caseSlot is null || matchAny is null)
            throw Missing("Kernel.Native.Switch.CaseSlot(string) and Switch.MatchAny, which the reference reads as: a Switch completes with the label of the case it runs");
        return [$"One outcome for each case, with the label of the case as its name. In the mode `{matchAny.GetRawConstantValue()}`, the activity ends on the label of each case that matches."];
    }

    // Kernel inputs the host fills from the definition's structure rather than from an authored input.
    private static string? MappedFrom(Type native, string input)
    {
        if (native != typeof(Kernel.Native.Switch))
            return null;
        var modeInput = native.GetField("ModeInput", BindingFlags.Public | BindingFlags.Static);
        var matchFirst = native.GetField("MatchFirst", BindingFlags.Public | BindingFlags.Static);
        var matchAny = native.GetField("MatchAny", BindingFlags.Public | BindingFlags.Static);
        if (modeInput is null || matchFirst is null || matchAny is null)
            throw Missing("Kernel.Native.Switch.ModeInput, MatchFirst and MatchAny, which the reference reads as: the host sets the Switch's mode from its structure");
        if (!string.Equals((string?)modeInput.GetRawConstantValue(), input, StringComparison.Ordinal))
            return null;
        return $"The mode of the Switch: `{matchAny.GetRawConstantValue()}`, or no value for `{matchFirst.GetRawConstantValue()}`";
    }

    private sealed record Absent(string Native, Func<Func<string, bool>, bool> Applies, JsonNode Value);

    private static IReadOnlyList<Absent> AbsentDefaults(object shape) =>
        ((IEnumerable)Read(shape, "AbsentDefaults")!).Cast<object>()
            .Select(entry => new Absent((string)Read(entry, "Native")!, (Func<Func<string, bool>, bool>)Read(entry, "Applies")!, (JsonNode)Read(entry, "Value")!))
            .ToArray();

    // A default the host binds when the node leaves the input out: always, or when another authored input is set.
    private static (string Value, string? Condition, JsonNode Raw)? AbsentDefault(IReadOnlyList<Absent> absent, string target, IReadOnlyList<string> authored)
    {
        foreach (var entry in absent.Where(entry => string.Equals(entry.Native, target, StringComparison.OrdinalIgnoreCase)))
        {
            if (entry.Applies(_ => false))
                return (Text(entry.Value), null, entry.Value);
            foreach (var other in authored)
            {
                if (entry.Applies(bound => string.Equals(bound, other, StringComparison.OrdinalIgnoreCase)))
                    return (Text(entry.Value), other, entry.Value);
            }
        }

        return null;
    }

    // The catalog's default as the kernel receives it: converted by a literal-only rule, else as it is.
    private static bool SameAsDeclared(AuthoredInput input, object rule, string? ruleKind, JsonNode hostValue)
    {
        if (input.DeclaredDefault is not { } declared)
            return false;
        var received = ruleKind == "Literal" ? ((Func<JsonNode?, JsonNode?>)Read(rule, "Convert")!)(declared.DeepClone()) : declared;
        return received is not null && JsonNode.DeepEquals(received, hostValue);
    }

    // A catalog default written as a time span ([-][d.]hh:mm:ss[.fffffff]), in milliseconds.
    private static long? DeclaredMilliseconds(AuthoredInput input) =>
        input.DeclaredDefault is JsonValue value && value.TryGetValue<string>(out var text) &&
        TimeSpan.TryParseExact(text, "c", System.Globalization.CultureInfo.InvariantCulture, out var span)
            ? (long)span.TotalMilliseconds
            : null;

    private static bool IsTypeDefault(object instance, PropertyInfo property)
    {
        var value = property.GetValue(instance);
        return value is null || property.PropertyType.IsValueType && Equals(value, Activator.CreateInstance(property.PropertyType));
    }

    private static string? BackgroundDefault(Kernel.Native.BackgroundAttribute? background, string target) =>
        background is { TimeoutInput: { } input, DefaultTimeoutMilliseconds: > 0 } && string.Equals(input, target, StringComparison.OrdinalIgnoreCase)
            ? Duration(background.DefaultTimeoutMilliseconds)
            : null;

    // The value the Native activity's property starts with. A literal-only input is converted to another unit or shape on
    // the way in, so its Native start value is shown only when it is not the type's own default.
    private static string? NativeDefault(object instance, PropertyInfo? property, bool literal)
    {
        if (property is null)
            return null;
        var value = property.GetValue(instance);
        if (value is null)
            return null;
        var type = property.PropertyType;
        var isTypeDefault = type.IsValueType && Equals(value, Activator.CreateInstance(type));
        if (literal && isTypeDefault)
            return null;
        return value switch
        {
            string { Length: 0 } => null,
            string text => text,
            bool flag => flag ? "true" : "false",
            JsonNode node => Text(node),
            Array { Length: 0 } => null,
            _ => JsonSerializer.Serialize(value),
        };
    }

    // An installed activity is created from the scope's services and only its bound inputs are set, so an unbound input
    // keeps the value the class gives it.
    private static Dictionary<string, string?> InstalledDefaults(Type type, IReadOnlyList<AuthoredInput> inputs)
    {
        var defaults = new Dictionary<string, string?>(StringComparer.Ordinal);
        object? instance;
        try
        {
            var constructor = type.GetConstructors().OrderBy(candidate => candidate.GetParameters().Length).First();
            var arguments = constructor.GetParameters().Select(parameter => parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null).ToArray();
            // A constructor runs the property initializers before its own body. A body that refuses a missing service
            // (here: null) has by then set every start value, so the instance is kept when only the body throws.
            instance = RuntimeHelpers.GetUninitializedObject(type);
            try
            {
                constructor.Invoke(instance, arguments);
            }
            catch (TargetInvocationException error) when (error.InnerException is ArgumentException)
            {
            }
        }
        catch (Exception error) when (error is TargetInvocationException or MemberAccessException or InvalidOperationException)
        {
            throw new GeneratorException($"Could not create {type.FullName} to read the values its inputs start with: {error.InnerException?.Message ?? error.Message}");
        }

        foreach (var (key, propertyName, _, _) in inputs)
        {
            var property = type.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
            var value = property?.GetValue(instance);
            defaults[key] = value switch
            {
                null => null,
                string { Length: 0 } => null,
                string text => text,
                bool flag => flag ? "true" : "false",
                Enum member => member.ToString(),
                TimeSpan span => span.ToString("c"),
                System.Collections.ICollection { Count: 0 } => null,
                _ when property!.PropertyType.IsValueType && Equals(value, Activator.CreateInstance(property.PropertyType)) => null,
                JsonElement element => element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? null : element.GetRawText(),
                _ => JsonSerializer.Serialize(value),
            };
        }

        return defaults;
    }

    private static object CreateNative(Type native)
    {
        try { return Activator.CreateInstance(native, nonPublic: true)!; }
        catch (Exception error) when (error is MissingMethodException or TargetInvocationException)
        {
            throw new GeneratorException($"Could not create the kernel's {native.FullName} to read its input defaults: {error.Message}");
        }
    }

    private static string Text(JsonNode node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : node.ToJsonString();

    internal static string Duration(long milliseconds)
    {
        var span = TimeSpan.FromMilliseconds(milliseconds);
        return span.TotalDays >= 1 && span.TotalDays % 1 == 0 ? Plural((long)span.TotalDays, "day")
            : span.TotalHours >= 1 && span.TotalHours % 1 == 0 ? Plural((long)span.TotalHours, "hour")
            : span.TotalSeconds >= 1 && span.TotalSeconds % 1 == 0 ? Plural((long)span.TotalSeconds, "second")
            : Plural(milliseconds, "millisecond");

        static string Plural(long count, string unit) => count == 1 ? $"1 {unit}" : $"{count:N0} {unit}s";
    }

    private static bool IsSubclassOfGeneric(Type type, Type generic)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == generic)
                return true;
        }

        return false;
    }

    private static object? Read(object target, string property) =>
        (target.GetType().GetProperty(property, Any | BindingFlags.Instance) ?? throw Missing($"{target.GetType().FullName}.{property}")).GetValue(target);

    private static object? Invoke(MethodInfo method, object? target, object argument)
    {
        try { return method.Invoke(target, [argument]); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            throw new GeneratorException($"{method.DeclaringType?.Name}.{method.Name}({argument}) failed: {error.InnerException.Message}");
        }
    }

    private static GeneratorException Missing(string what) => new(
        $"The reference generator reads the workflow kernel's definitions by reflection and could not find {what}. " +
        "Update tools/docs/reference/Elsa.Docs.Reference/KernelRules.cs to read them where they now live.");
}
