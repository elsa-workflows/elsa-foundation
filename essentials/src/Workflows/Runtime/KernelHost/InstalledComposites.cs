using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Contracts = Elsa.Activities;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>
/// The composites a host or module installs, run on the kernel (spec 1265, ADR 0101 slice 4): each registration whose class
/// derives from <see cref="Contracts.CompositeActivity"/>. For every callback of an installed composite's node the engine
/// asks this runner, which resolves the registration the node pins through the activity registry, creates the class in a
/// service scope of its own (a fresh object per callback), sets its <see cref="Contracts.ActivityInputAttribute"/> properties
/// from the node's bindings as they evaluate now, and calls it with a <see cref="Contracts.CompositeContext"/> over the
/// engine's own context. No callback of a second contract is involved: the class decides, the engine schedules.
/// </summary>
/// <remarks>
/// A callback that throws faults the composite with the exception's type and message, and its running and scheduled
/// children are cancelled with it. So does a request the engine does not take from it: a child that is not its own, an
/// activation it does not run, an outcome it does not declare, a non-text history entry. A callback that leaves the composite
/// running with no child running or scheduled faults it (<c>hosted.composite-stalled</c>), so a run never waits on it
/// for nothing. A binding that does not evaluate is left to the engine, which faults the composite naming the input.
/// State is committed as <c>{ "version": n, "state": … }</c> and migrated through the class's
/// <see cref="Contracts.CompositeActivity.MigrateState"/> when the class's state version differs.
/// </remarks>
internal sealed class InstalledComposites(IServiceScopeFactory scopes,
    Func<Native.CompositeContext, Contracts.CompositeContext, Contracts.CompositeContext>? testContext = null) : Native.INativeHostedComposites
{
    internal const string StalledCode = "hosted.composite-stalled";
    internal const string ChildUnknownCode = "hosted.composite-child-unknown";
    internal const string ActivationUnknownCode = "hosted.composite-activation-unknown";
    internal const string RecordUnsupportedCode = "hosted.composite-record-unsupported";
    internal const string UnregisteredCode = "hosted.composite-unregistered";
    internal const string InputInvalidCode = "hosted.input-invalid";

    private const string VersionMember = "version", StateMember = "state";

    private static readonly ConcurrentDictionary<Type, (string Key, PropertyInfo Property)[]> InputProperties = new();
    private readonly ConcurrentDictionary<(string Type, string? Version), Contracts.ActivityRegistration> _registrations = new();

    public void Execute(Native.NativeHostedComposite composite, Native.CompositeContext context) =>
        Run(composite, context, (activity, adapted) => activity.Execute(adapted));

    public void OnChildCompleted(Native.NativeHostedComposite composite, Native.CompositeContext context, Native.ChildCompleted child) =>
        Run(composite, context, (activity, adapted) => activity.OnChildCompleted(adapted,
            new Contracts.ChildCompleted(child.Frame, child.Node, child.Outcome, ToElement(child.Result), child.Tag)
            {
                Outcomes = child.Outcomes,
                Faulted = child.Faulted
            }), completedChild: child);

    public void OnChildFaulted(Native.NativeHostedComposite composite, Native.CompositeContext context, Native.ChildFaulted child)
    {
        var fault = new Contracts.ActivityFault(child.Fault.Code, child.Fault.Message,
            category: child.Fault.Category, faultType: child.Fault.FaultType);
        var delivered = new Contracts.ChildFaulted(child.Frame, child.Node, fault, child.Tag);
        Run(composite, context, (activity, adapted) => activity.OnChildFaulted(adapted, delivered), delivered);
    }

    public string? IterationOf(Native.NativeHostedComposite composite, JsonNode? state, Native.NativeChildActivation child)
    {
        // Called on an object without bound inputs, which uses no services (ADR 0101 rule 1); an answer it cannot give is
        // none. The engine asks while it runs a child, so a class that cannot answer (it is gone, its state is of a version
        // it cannot read, or it throws) never ends the turn: the composite faults at its own next callback instead.
        try
        {
            using var scope = scopes.CreateScope();
            if (Create(scope.ServiceProvider, composite) is not { } activity) return null;
            var current = ReadState(activity, state, out _);
            return activity.IterationOf(current, new Contracts.ChildActivation(child.Frame, child.Node, child.Tag, Variables(child.Scope)));
        }
        catch (Exception) { return null; }
    }

    public bool TryPrepareRetry(Native.NativeHostedComposite composite, JsonNode? state, Native.NativeChildActivation child,
        out JsonNode? prepared)
    {
        prepared = null;
        try
        {
            using var scope = scopes.CreateScope();
            if (Create(scope.ServiceProvider, composite) is not { } activity) return false;
            var current = ReadState(activity, state, out _);
            var activation = new Contracts.ChildActivation(child.Frame, child.Node, child.Tag, Variables(child.Scope));
            if (activity.PrepareRetry(current, activation) is not { } replacement) return false;
            prepared = Envelope(activity.StateVersion, replacement);
            return true;
        }
        catch (Exception)
        {
            // A pure callback that cannot prepare this child leaves the current recovery obligation alone.
            return false;
        }
    }

    public bool TryMigrateStructure(Native.NativeHostedComposite composite, JsonNode? before, JsonNode? after, JsonNode? state,
        out JsonNode? prepared)
    {
        prepared = null;
        try
        {
            using var scope = scopes.CreateScope();
            if (Create(scope.ServiceProvider, composite) is not { } activity) return false;
            var current = ReadState(activity, state, out _);
            var move = new Contracts.StructureMove(ToElement(before) ?? NullStructure, ToElement(after) ?? NullStructure, current);
            var migration = activity.MigrateStructure(move);
            if (migration.Refusal is not null) return false;
            prepared = Envelope(activity.StateVersion, migration.State);
            return true;
        }
        catch (Exception)
        {
            // A failed migration callback leaves the source checkpoint and its waits untouched.
            return false;
        }
    }

    private static readonly JsonElement NullStructure = JsonSerializer.SerializeToElement<object?>(null);

    private void Run(Native.NativeHostedComposite composite, Native.CompositeContext context,
        Action<Contracts.CompositeActivity, Contracts.CompositeContext> callback, Contracts.ChildFaulted? deliveredFault = null,
        Native.ChildCompleted? completedChild = null)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var registration = Resolve(scope.ServiceProvider, composite);
            if (registration?.Create(scope.ServiceProvider) is not Contracts.CompositeActivity activity)
            {
                FaultWithChildren(context, new Native.ActivityFault(UnregisteredCode,
                    $"'{composite.Activity}' {composite.PinnedVersion} is not registered as a composite on this host. Install it, or republish the workflow from source."));
                return;
            }
            // State is migrated on the object as IterationOf sees it, before any input is bound (ADR 0101 rule 1).
            if (MigrateState(activity, context) is { } refused)
            {
                FaultWithChildren(context, refused);
                return;
            }
            var retry = registration.CompositeInputRetry;
            if (deliveredFault is null && context.CanStageCompositeInputs &&
                (completedChild is null ? retry.OnStart : retry.OnBodyCompleted && !completedChild.Faulted))
                context.BeginCompositeInputs(completedChild);
            else if (context.HasPendingCompositeInputs)
            {
                FaultWithChildren(context, new Native.ActivityFault("hosted.composite-retry-unavailable",
                    "The registered composite cannot continue the saved input evaluation."));
                return;
            }
            // A class that declares repeatable inputs reads each one where its callback needs it.
            if (retry == default) Bind(activity, context);
            var adapted = new Context(context, composite, activity, deliveredFault);
            callback(activity, testContext?.Invoke(context, adapted) ?? adapted);
        }
        // A binding that does not evaluate is the engine's to fault, naming the node and the input; the children go first.
        // A host that cannot evaluate for now (its shell reloads) abandons the turn, which is run again: nothing is committed.
        catch (Native.NativeExpressionsUnavailableException) { throw; }
        catch (Native.NativeExpressionException failed)
        {
            if (!context.Live) return;
            if (context.RetainCompositeInputs(failed)) throw;
            foreach (var activation in context.Activations) context.Cancel(activation.Frame);
            throw;
        }
        catch (Exception error)
        {
            if (!context.Live) return;
            FaultWithChildren(context, error is Refusal refusal ? refusal.Fault : ExceptionFault(error));
            return;
        }
        if (context.Live && context.Activations.Count == 0)
            FaultWithChildren(context, new Native.ActivityFault(StalledCode,
                $"'{composite.Activity}' neither completed nor left a child running or scheduled, so it would wait for nothing. Complete it, fault it, or schedule a child in each callback."));
    }

    private static Native.ActivityFault ToNativeFault(Contracts.ActivityFault fault) =>
        new(fault.Code, fault.Message) { Category = fault.Category, FaultType = fault.FaultType };

    // A direct composite fault cancels its children. Propagating a delivered child fault leaves the drain to the incident strategy.
    private static void FaultWithChildren(Native.CompositeContext context, Native.ActivityFault fault)
    {
        foreach (var activation in context.Activations) context.Cancel(activation.Frame);
        context.Fault(fault);
    }

    // Recovery display does not activate the registration or migrate its state. It only uses the pure
    // projection owned by the class behind this exact registered node.
    internal static long? ProjectRecoveryPosition(IServiceProvider services, Contracts.ActivityRegistration registration,
        Native.Frame owner, Native.Frame child)
    {
        if (registration is not
            {
                Unavailable: null, FactoryBindsDeclaredImplementation: true, ImplementationType: { } implementation,
                Descriptor: { Kind: Contracts.ActivityKind.Composite } descriptor
            } ||
            registration.BindingImplementationType != implementation ||
            !typeof(Contracts.CompositeActivity).IsAssignableFrom(implementation) ||
            owner.State is not JsonObject envelope || envelope[VersionMember] is not JsonValue version ||
            !version.TryGetValue<int>(out var stateVersion) || stateVersion <= 0 ||
            envelope[StateMember] is not JsonObject state ||
            services.GetKeyedService<Func<int, JsonElement, Contracts.ChildActivation, long?>>(implementation) is not { } project)
            return null;

        var type = Native.Burst.TypeKey(new Native.Node(owner.Node, typeof(Native.HostedComposite))
        {
            Hosted = new Native.HostedActivityRef(descriptor.Type, External: false)
        });
        if (owner.ActivityType is { } recorded && recorded != type) return null;

        try
        {
            var activation = new Contracts.ChildActivation(child.Id, child.Node, child.Tag, Variables(child.Scope));
            return project(stateVersion, JsonSerializer.SerializeToElement(state), activation) is >= 0 and var position
                ? position
                : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private Contracts.CompositeActivity? Create(IServiceProvider services, Native.NativeHostedComposite composite)
        => Resolve(services, composite)?.Create(services) as Contracts.CompositeActivity;

    private Contracts.ActivityRegistration? Resolve(IServiceProvider services, Native.NativeHostedComposite composite)
    {
        // A registration is resolved once per pin; its factory takes the callback's own scope.
        var key = (composite.Activity, composite.PinnedVersion);
        if (!_registrations.TryGetValue(key, out var registration) && composite.PinnedVersion is { } version &&
            services.GetService<Contracts.IActivityRegistry>()?.Find(composite.Activity, version) is { } found)
            registration = _registrations.GetOrAdd(key, found);
        return registration;
    }

    // Each input property is set from its binding as it evaluates now (ADR 0101 rule 2); an unbound or null one keeps its default.
    private static void Bind(Contracts.CompositeActivity activity, Native.CompositeContext context)
    {
        foreach (var (key, property) in InputProperties.GetOrAdd(activity.GetType(), Discover))
        {
            if (ReadInput(activity.GetType(), context, key) is not { } value) continue;
            object? converted;
            try { converted = JsonConversionContract.For(property.PropertyType, property).Read(JsonSerializer.SerializeToElement(value), property.PropertyType, report: null); }
            catch (Exception error) when (error is JsonException or NotSupportedException or InvalidOperationException)
            {
                throw new Refusal(new(InputInvalidCode, $"Input '{key}' does not hold a value of type {property.PropertyType.Name}."));
            }
            property.SetValue(activity, converted);
        }
    }

    // Spec 1232 (FR-003, FR-012): a null for an input that does not accept null takes the type's default under DefaultOnNull,
    // where it has one, and otherwise faults the composite as a binding that does not evaluate does.
    private static JsonNode? ReadInput(Type activity, Native.CompositeContext context, string key) => context.Input(key, value =>
    {
        if (value is not null && value.GetValueKind() != JsonValueKind.Null) return value;
        if (!RegisteredLeafInvocation.RefusesNull(activity, key, out var type)) return null;
        var target = $"{activity.Name}'s input '{key}'";
        if (!context.DefaultOnNull || !NullPolicyDefaults.TryGetTypeDefault(type, out var typeDefault))
            throw new Native.NativeExpressionException($"{Native.NullInputCodes.Refused}: {target} does not accept null.")
                { Code = Native.NullInputCodes.Refused };
        context.WarnNullDefaulted(target);
        return JsonSerializer.SerializeToNode(typeDefault, type);
    });

    private static (string Key, PropertyInfo Property)[] Discover(Type type) =>
        [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanWrite && property.GetCustomAttribute<Contracts.ActivityInputAttribute>() is not null)
            .Select(property => (property.GetCustomAttribute<Contracts.ActivityInputAttribute>()!.Key ?? property.Name, property))];

    // State written by an earlier state version is migrated before the callback runs, and committed in its new shape.
    private static Native.ActivityFault? MigrateState(Contracts.CompositeActivity activity, Native.CompositeContext context)
    {
        try
        {
            var state = ReadState(activity, context.RawState, out var migrated);
            if (migrated) context.RawState = Envelope(activity.StateVersion, state);
            return null;
        }
        catch (Contracts.ActivityStateVersionException unsupported) { return new(unsupported.Fault.Code, unsupported.Fault.Message); }
    }

    private static JsonElement? ReadState(Contracts.CompositeActivity activity, JsonNode? stored, out bool migrated)
    {
        migrated = false;
        if (stored is not JsonObject envelope) return null;
        var version = envelope[VersionMember]?.GetValue<int>() ?? activity.StateVersion;
        var state = ToElement(envelope[StateMember]);
        if (version == activity.StateVersion || state is not { } current) return state;
        migrated = true;
        return activity.MigrateState(version, current);
    }

    private static JsonObject Envelope(int version, JsonElement? state) =>
        new() { [VersionMember] = version, [StateMember] = state is { } value ? JsonNode.Parse(value.GetRawText()) : null };

    private static Native.ActivityFault ExceptionFault(Exception error)
    {
        var cause = error is TargetInvocationException { InnerException: { } inner } ? inner : error;
        var message = cause.GetType().FullName + ": " + cause.Message;
        return new("exception", message[..Math.Min(message.Length, 2048)]);
    }

    private static JsonElement? ToElement(JsonNode? node) =>
        node is null ? null : JsonSerializer.SerializeToElement(node);

    private static IReadOnlyDictionary<string, JsonElement> Variables(IReadOnlyDictionary<string, JsonNode?>? scope) =>
        scope is null
            ? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            : scope.ToDictionary(pair => IterationVariableNames.Expose(pair.Key), pair => ToElement(pair.Value) ?? NullStructure, StringComparer.Ordinal);

    /// <summary>A request of the composite this host does not take: the composite faults with it.</summary>
    private sealed class Refusal(Native.ActivityFault fault) : Exception(fault.Message)
    {
        public Native.ActivityFault Fault { get; } = fault;
    }

    /// <summary>The public contract's context over the engine's context of one callback.</summary>
    private sealed class Context(Native.CompositeContext native, Native.NativeHostedComposite composite, Contracts.CompositeActivity activity,
        Contracts.ChildFaulted? deliveredFault) : Contracts.CompositeContext
    {
        public override string ActivityId => native.Node.Id;
        public override string ActivationId => native.FrameId;

        public override IReadOnlyList<Contracts.ChildActivation> Running =>
            [.. native.Activations.Select(activation => new Contracts.ChildActivation(activation.Frame, activation.Node, activation.Tag, Variables(activation.Scope)))];

        public override string? StartAt => native.PendingTrigger;

        public override IReadOnlyList<string> Children(string slot) =>
            [.. native.Node.Children.Where(child => StringComparer.Ordinal.Equals(child.Slot, slot)).Select(child => child.Id)];

        public override T? Structure<T>() where T : default => native.Structure is { } structure ? structure.Deserialize<T>(JsonBaseline.Options) : default;

        public override JsonElement? Input(string key) => native.Node.Inputs.ContainsKey(key)
            ? ToElement(ReadInput(activity.GetType(), native, key)) ?? NullStructure
            : null;

        public override T? GetState<T>() where T : default =>
            native.RawState is JsonObject envelope && envelope[StateMember] is { } state ? state.Deserialize<T>(JsonBaseline.Options) : default;

        public override void SetState<T>(T state)
        {
            RequireLive();
            native.RawState = Envelope(activity.StateVersion, JsonSerializer.SerializeToElement(state, JsonBaseline.Options));
        }

        public override void Schedule(string child, string? tag = null, IReadOnlyDictionary<string, JsonElement>? variables = null) =>
            ScheduleChild(child, tag, variables, retryable: false);

        public override void ScheduleForRetry(string child, string? tag = null, IReadOnlyDictionary<string, JsonElement>? variables = null) =>
            ScheduleChild(child, tag, variables, retryable: true);

        private void ScheduleChild(string child, string? tag, IReadOnlyDictionary<string, JsonElement>? variables, bool retryable)
        {
            RequireLive();
            var node = native.Node.Children.FirstOrDefault(candidate => StringComparer.Ordinal.Equals(candidate.Id, child)) ??
                throw new Refusal(new(ChildUnknownCode, $"'{composite.Activity}' scheduled '{child}', which is not one of its children."));
            native.ScheduleChild(node, tag, variables?.ToDictionary(pair => IterationVariableNames.Store(native.Node.Id, pair.Key),
                pair => JsonNode.Parse(pair.Value.GetRawText()), StringComparer.Ordinal), retryable);
        }

        public override void Cancel(string activation)
        {
            RequireLive();
            if (!native.Activations.Any(running => StringComparer.Ordinal.Equals(running.Frame, activation)))
                throw new Refusal(new(ActivationUnknownCode, $"'{composite.Activity}' cancelled '{activation}', which is no running activation of its children."));
            native.Cancel(activation);
        }

        public override void Complete(string outcome = "Done", JsonElement? result = null)
        {
            Finish([outcome], result);
            native.Complete(outcome, ToNode(result));
        }

        public override void CompleteWithOutcomes(IReadOnlyList<string> outcomes, JsonElement? result = null)
        {
            ArgumentNullException.ThrowIfNull(outcomes);
            Finish(outcomes, result);
            native.Complete(outcomes, ToNode(result));
        }

        private void Finish(IReadOnlyList<string> outcomes, JsonElement? result)
        {
            RequireLive();
            if (result is not null && !DeclaresResult(activity.GetType()))
                throw new Refusal(new("hosted.result-undeclared",
                    $"'{composite.Activity}' completed with a result, which it does not declare. Derive it from CompositeActivity<TResult>."));
            foreach (var outcome in outcomes)
                if (composite.Outcomes.Count > 0 && !composite.Outcomes.Contains(outcome, StringComparer.Ordinal))
                    throw new Refusal(new("hosted.outcome-undeclared",
                        $"'{composite.Activity}' completed on outcome '{outcome}', which it does not declare. It declares: {string.Join(", ", composite.Outcomes)}."));
            // A capture can still fail while completing, so cancel the remaining children before recording completion.
            foreach (var activation in native.Activations) native.Cancel(activation.Frame);
        }

        private static bool DeclaresResult(Type type)
        {
            for (var candidate = type; candidate is not null; candidate = candidate.BaseType)
                if (candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(Contracts.CompositeActivity<>))
                    return true;
            return false;
        }

        private static JsonNode? ToNode(JsonElement? value) => value is { } json ? JsonNode.Parse(json.GetRawText()) : null;

        public override bool CompleteIfDescendantFaulted()
        {
            RequireLive();
            if (!native.DescendantFaulted) return false;
            native.CompleteFaulted();
            return true;
        }

        public override void Fault(Contracts.ActivityFault fault)
        {
            RequireLive();
            FaultWithChildren(native, ToNativeFault(fault));
        }

        public override void PropagateChildFault(Contracts.ChildFaulted child)
        {
            RequireLive();
            if (!ReferenceEquals(child, deliveredFault))
                throw new InvalidOperationException("The composite can propagate only the fault delivered to its current callback.");
            native.Fault(ToNativeFault(child.Fault));
        }

        public override void Record(JsonElement entry)
        {
            RequireLive();
            if (entry.ValueKind != JsonValueKind.String)
                throw new Refusal(new(RecordUnsupportedCode, $"'{composite.Activity}' recorded a history entry that is not text."));
            var message = entry.GetString()!;
            native.Record($"activity:{ActivationId}:{ActivityId}:{message}");
        }

        private void RequireLive()
        {
            if (!native.Live) throw new InvalidOperationException($"'{composite.Activity}' has already ended in this callback.");
        }
    }
}
