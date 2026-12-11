using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>
/// The .NET activities a host or module installs, run on the kernel: each registered <see cref="IActivity"/> that runs
/// once and finishes, such as an <c>Activity&lt;TResult&gt;</c>. Publishing refuses one this host does not run
/// (<see cref="Refusal"/>). A run creates the activity from the scope's services, sets its inputs by their keys, runs it
/// and answers with its result as JSON. Each input is read, and the result written, with the JSON conversion its own
/// property or type declares (<see cref="JsonConversionContract"/>), as before the kernel, so that an enum authored by
/// its member's name sets the input and the contract's result paths read the result. A shell that registers no types
/// installs none.
/// </summary>
internal sealed class InstalledActivities(IWellKnownTypeRegistry? types)
{
    private static readonly ConcurrentDictionary<PropertyInfo, JsonConversionContract> Conversions = new();
    private static readonly ConcurrentDictionary<Type, IReadOnlyDictionary<string, PropertyInfo>> InputProperties = new();
    private static readonly ConcurrentDictionary<PropertyInfo, bool> AcceptsNull = new();

    /// <summary>Why this host does not run the installed activity registered under <paramref name="activity"/>, or null.</summary>
    public string? Refusal(string activity)
    {
        if (types is null || !types.TryGetTypeOrDefault(activity, out var type) || !IsInstalled(type))
            return $"{activity} is an activity this host does not know. Remove the node, or replace it with an activity this host runs.";
        return Refusal(type);
    }

    internal static string? Refusal(Type type)
    {
        var (gap, unloadable) = Inspect(type);
        if (unloadable is not null)
            return $"{type.Name} cannot be loaded on this host ({unloadable.Message.TrimEnd('.')}). Deploy what it needs, or remove the node.";
        return gap switch
        {
            null => null,
            // A class on the old runtime core has no callbacks for its children; the public contract has (spec 1265).
            InstalledActivityGap.StructureInput => $"{type.Name} {Describe(InstalledActivityGap.StructureInput)} on the old activity contract, " +
                "which has no callbacks for its children. Derive it from Elsa.Activities.CompositeActivity and register it with AddActivity to run it on this host.",
            { } need => $"{type.Name} {Describe(need)}, which this host does not run for installed activities yet. " +
                "Remove the node, or replace it with an activity this host runs."
        };
    }

    /// <summary>What an installed activity needs that this host does not run yet, in words that fit "{Activity} …".</summary>
    public static string Describe(InstalledActivityGap gap) => gap switch
    {
        InstalledActivityGap.Waits => "waits before it finishes",
        InstalledActivityGap.StructureInput => "takes child activities (a structure input)",
        InstalledActivityGap.CredentialInput => "has a credential input",
        _ => throw new ArgumentOutOfRangeException(nameof(gap), gap, "No description for this installed-activity gap."),
    };

    private static bool IsInstalled(Type type) => typeof(IActivity).IsAssignableFrom(type) && type is { IsAbstract: false, IsInterface: false };

    // A trigger waits for its stimulus; a stateful activity suspends. Structure and credential inputs are read from the same
    // attributes the CLR scanner reads to build the activity's contract. A connection input runs (#6396): its value is a
    // reference with no secret, and the activity resolves the connection itself through the services of its run's scope. A type whose members cannot be reflected
    // (a property type in an assembly that is not deployed) is left out of the toolbox scan, and refused at publish and at run.
    private static (InstalledActivityGap? Gap, Exception? Unloadable) Inspect(Type type)
    {
        try { return (ReadGap(type), null); }
        catch (Exception error) when (error is TypeLoadException or FileNotFoundException or FileLoadException or ReflectionTypeLoadException or BadImageFormatException)
        {
            return (null, error);
        }
    }

    private static InstalledActivityGap? ReadGap(Type type) =>
        typeof(IStatefulActivity).IsAssignableFrom(type) || type.IsDefined(typeof(TriggerActivityAttribute), inherit: false) ? InstalledActivityGap.Waits
        : type.IsDefined(typeof(ActivityStructureAttribute), inherit: false) || type.IsDefined(typeof(ActivityChildSlotAttribute), inherit: false)
            ? InstalledActivityGap.StructureInput
        : InputProperties.GetOrAdd(type, Discover).Values.Any(property => FindAttribute(property)?.IsCredential == true) ? InstalledActivityGap.CredentialInput
        : null;

    /// <summary>Runs one activation of an installed activity with services from <paramref name="services"/>.</summary>
    /// <remarks>
    /// #6396: what the activity revealed from a secret while it ran (a connection's credentials) is registered with the
    /// scope's <see cref="IRuntimeSecretMask"/> under its invocation. The fault text this host records is masked with it,
    /// whether the activity returned the fault or threw while it ran or was disposed, and the values are released when the
    /// activation ends. <paramref name="appliesConnections"/> says whether the host applies its tenant's connections to
    /// this run; when it does not, the scope's <see cref="Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission"/> is
    /// closed, so a connection applicator refuses any connection, and an activity whose connection input is bound faults
    /// before any input is set or it runs. Through <c>IHttpConnectionApplicator</c> it can never resolve another tenant's
    /// connection, as a protected HTTP job declines one. Spec 1260: both refusals fault the step with
    /// <see cref="Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission.NotAdmittedCode"/>; an applicator's
    /// refusal the activity throws keeps that code and its message.
    /// </remarks>
    public ValueTask<Native.Transition> RunAsync(IServiceProvider services, Native.NativeHostedCall call, CancellationToken cancellationToken,
        bool appliesConnections = true) =>
        RunCoreAsync(services, call, dispose: null, cancellationToken, appliesConnections);

    /// <summary>
    /// Runs one activation with services from <paramref name="scope"/>. Its outcome is masked before the scope is disposed,
    /// and what a scoped service throws while the scope is disposed is masked as the activity's own exception is; a scope
    /// that ends releases the revealed values with it.
    /// </summary>
    public ValueTask<Native.Transition> RunInScopeAsync(AsyncServiceScope scope, Native.NativeHostedCall call, CancellationToken cancellationToken,
        bool appliesConnections) =>
        RunCoreAsync(scope.ServiceProvider, call, scope.DisposeAsync, cancellationToken, appliesConnections);

    private async ValueTask<Native.Transition> RunCoreAsync(IServiceProvider services, Native.NativeHostedCall call, Func<ValueTask>? dispose,
        CancellationToken cancellationToken, bool appliesConnections)
    {
        // The occurrence is the node at its iteration path, which a replay keeps; Native's frame ids it does not. Its
        // attempt ids are named after it, as before the kernel.
        var invocation = string.IsNullOrEmpty(call.IterationPath) ? call.Node : $"{call.Node}@{call.IterationPath}";
        // Resolved before anything the activity uses, so the scope disposes it last: a service that fails while the scope
        // is disposed fails while the mask still holds what the activity revealed.
        var mask = services.GetService<IRuntimeSecretMask>();
        // Closed before the activity is created, so a connection applicator in this scope refuses every connection,
        // whether the reference came from a bound input or the activity built it itself.
        if (!appliesConnections) services.GetService<Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission>()?.Close();
        var scopeEnded = false;
        try
        {
            Native.Transition transition;
            try
            {
                // Masked before the scope is disposed: a replacement mask that forgets its values when it is disposed
                // has them still.
                try
                {
                    transition = Masked(await RunUnmaskedAsync(services, call, invocation, appliesConnections, cancellationToken), mask, invocation);
                }
                catch (Exception error) when (!appliesConnections && !cancellationToken.IsCancellationRequested &&
                    ThrownNotAdmitted(error) is { } refused)
                {
                    transition = Truncated(Masked(refused, mask, invocation));
                }
                catch (Exception error) when (!cancellationToken.IsCancellationRequested && mask?.HasRegistrations(invocation) == true)
                {
                    transition = MaskedFault(error, mask, invocation);
                }
            }
            finally
            {
                if (dispose is not null)
                {
                    await dispose();
                    scopeEnded = true;
                }
            }
            return transition;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested) { throw; }
        // An exception is recorded as the hosted activity's boundary records it, masked; without registrations it goes on
        // to that boundary unchanged. Here it is one the scope threw while it was disposed.
        catch (Exception error) when (mask?.HasRegistrations(invocation) == true)
        {
            return MaskedFault(error, mask, invocation);
        }
        finally
        {
            // A scope that ended released the values with it, and a mask it disposed is not used again.
            if (!scopeEnded) mask?.Release(invocation);
        }
    }

    private static Native.Transition MaskedFault(Exception error, IRuntimeSecretMask mask, string invocation)
    {
        var cause = error is TargetInvocationException { InnerException: { } inner } ? inner : error;
        var message = mask.Mask(invocation, cause.GetType().FullName + ": " + cause.Message);
        return Fault("exception", message[..Math.Min(message.Length, 2048)]);
    }

    private async ValueTask<Native.Transition> RunUnmaskedAsync(IServiceProvider services, Native.NativeHostedCall call, string invocation,
        bool appliesConnections, CancellationToken cancellationToken)
    {
        IActivity activity;
        if (call.PinnedVersion is { } pin)
        {
            var registry = services.GetService<Elsa.Activities.IActivityRegistry>();
            var registration = registry?.Find(call.Activity, pin);
            if (registration is null || LegacyActivitySource.BridgeFor(registration) is not { NativeTwin: null })
                return Fault("hosted.unavailable", $"Install a compatible registration for {call.Activity} at pinned version {pin}.");
            if (registration.Unavailable is { } unavailable)
                return Fault("hosted.unavailable", unavailable);
            activity = ((LegacyActivitySource.LegacyImplementation)registration.Create(services)).Activity;
        }
        else
        {
            if (Refusal(call.Activity) is { } refused) return Fault("hosted.unavailable", refused);
            types!.TryGetTypeOrDefault(call.Activity, out var installedType);
            activity = (IActivity)ActivatorUtilities.CreateInstance(services, installedType);
        }
        var type = activity.GetType();
        try
        {
            // Checked on the type the host created, pinned or not, before any input is set or the activity runs.
            // Spec 1260: the same code and message a connection applicator refuses with for a closed admission.
            if (!appliesConnections && BoundConnection(type, call) is { } connection)
                return NotAdmitted(type, connection);
            if (Hydrate(activity, type, call) is { } invalid) return invalid;
            var context = new ActivityExecutionContext(call.Instance, invocation,
                $"{invocation}:attempt:{call.Attempt.ToString(CultureInfo.InvariantCulture)}", call.Node,
                cancellationToken, triggerPayload: null, triggerNodeId: null, operationKey: call.EffectKey, targetOperationKey: null)
            {
                // Spec 1232: an activity that evaluates a script itself passes the workflow's policy on.
                UndefinedAsNull = call.UndefinedAsNull,
            };
            return await activity.ExecuteAsync(context) switch
            {
                // The kernel routes one outcome per completion. A selection of several, or of none (spec 1208), has no
                // kernel form yet, so it faults here instead of quietly taking one branch.
                IActivityCompletionTransition { Selection: var selection } done => selection.ResolveNames() is [var outcome]
                    ? new Native.Transition(Native.TransitionKind.Complete, Result(done), outcome)
                    : Fault("hosted.selection-unsupported",
                        $"{type.Name} finished with {(selection.IsEmpty ? "no outcome" : "outcomes " + string.Join(", ", selection.ResolveNames()))}, and this host routes exactly one outcome per completion."),
                IActivityFaultTransition { Fault: var fault } => Fault(fault.Code, fault.Message),
                IActivityCancellationTransition { Reason: var reason } => new Native.Transition(Native.TransitionKind.Cancel, Outcome: "Cancelled",
                    Fault: new Native.ActivityFault("cancelled", reason)),
                var other => Fault("hosted.suspend-unsupported",
                    $"{type.Name} ended in {other.Kind}, which installed activities cannot do on this host yet. Let it finish when it runs."),
            };
        }
        finally
        {
            switch (activity)
            {
                case IAsyncDisposable disposable: await disposable.DisposeAsync(); break;
                case IDisposable disposable: disposable.Dispose(); break;
            }
        }
    }

    // The key of the first connection input of type the call binds to a value, or null.
    private static string? BoundConnection(Type type, Native.NativeHostedCall call)
    {
        var properties = InputProperties.GetOrAdd(type, Discover);
        return call.Inputs.Where(input => input.Value is not null)
            .Select(input => input.Key)
            .FirstOrDefault(key => properties.TryGetValue(key, out var property) && Attribute.IsDefined(property, typeof(ActivityConnectionAttribute), inherit: true));
    }

    /// <summary>The fault of an installed activity whose connection input is bound in a run the host applies no connections to.</summary>
    private static Native.Transition NotAdmitted(Type type, string input) =>
        Fault(Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission.NotAdmittedCode,
            Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission.NotAdmittedMessage($"{type.Name}'s connection input '{input}'"));

    // Spec 1260: what an activity throws when a connection applicator refuses it for the closed admission (a connector's
    // ConnectionUnavailableException) carries the not-admitted code. It faults the step with that code and its own message,
    // so the refusal does not read as a generic exception; nothing else that is thrown is recorded differently.
    private static Native.Transition? ThrownNotAdmitted(Exception error)
    {
        var cause = error is TargetInvocationException { InnerException: { } inner } ? inner : error;
        return cause is Elsa.Workflows.Runtime.Core.Contracts.IRuntimeFaultClassification
            { FailureCode: Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission.NotAdmittedCode }
            ? Fault(Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission.NotAdmittedCode, cause.Message)
            : null;
    }

    // Cut after masking, as MaskedFault does: a secret cut in two no longer matches its registered value.
    private static Native.Transition Truncated(Native.Transition transition) =>
        transition.Fault is { Message.Length: > 2048 } fault
            ? transition with { Fault = fault with { Message = fault.Message[..2048] } }
            : transition;

    // A returned fault's message, and a cancellation's reason, are masked; codes are not (as IRuntimeSecretMask documents).
    private static Native.Transition Masked(Native.Transition transition, IRuntimeSecretMask? mask, string invocation) =>
        transition.Fault is { } fault && mask?.HasRegistrations(invocation) == true
            ? transition with { Fault = fault with { Message = mask.Mask(invocation, fault.Message) } }
            : transition;

    // A unit result serializes as {}, as it did before the kernel, so a contract that requires a result reads one.
    private static JsonNode? Result(IActivityCompletionTransition done) =>
        done.Result is null ? null : JsonSerializer.SerializeToNode(JsonConversionContract.For(done.ResultType).Write(done.Result, done.ResultType));

    private static Native.Transition? Hydrate(IActivity activity, Type type, Native.NativeHostedCall call)
    {
        var properties = InputProperties.GetOrAdd(type, Discover);
        foreach (var (key, value) in call.Inputs)
        {
            if (!properties.TryGetValue(key, out var property))
                return Fault("hosted.input-unknown", $"{type.Name} has no input '{key}'. Republish the workflow against the installed activity.");
            var admitted = value;
            // Spec 1232 (#6794): a null for an input that does not accept null takes the type's default under DefaultOnNull,
            // where it has one, and otherwise faults the activity before it runs.
            if (admitted is null && !AcceptsNull.GetOrAdd(property, AcceptsNullValue))
            {
                if (!call.DefaultOnNull || !NullPolicyDefaults.TryGetTypeDefault(property.PropertyType, out var typeDefault))
                    return Fault(Native.NullContract.RefusedCode, $"{Native.NullContract.RefusedCode}: {type.Name}'s input '{key}' does not accept null.");
                admitted = JsonSerializer.SerializeToNode(typeDefault, property.PropertyType);
                call.Warn?.Invoke(new Native.NativeWarning(Native.NullContract.DefaultedCode,
                    $"{type.Name}'s input '{key}' used its type default because DefaultOnNull is enabled.", Information: true));
            }
            // Spec 1207 FR-012 (#6795): a JSON member the input's type does not match is a warning on the step, naming the
            // member's path and the type; with a protected value it names the input only.
            var isProtected = call.ProtectedInputs.Contains(key, StringComparer.Ordinal);
            Action<JsonConversionDiagnostic>? report = call.Warn is not { } warn ? null : diagnostic =>
            {
                var warning = ExecutionWarning.FromJsonConversion(diagnostic.Code, diagnostic.Path, diagnostic.TargetType, diagnostic.Converter, $"args.{key}");
                warning = (isProtected ? warning.ProtectedForm ?? warning : warning).WithDetail("input", key);
                warn(new Native.NativeWarning(warning.Code, warning.Message, warning.Severity == ExecutionWarningSeverity.Information, warning.Details));
            };
            try
            {
                // Publishing keeps the authored value, so an enum arrives as the member name the catalog records and Studio
                // offers. The input's own contract reads that, and a conversion or converter the property declares.
                property.SetValue(activity, admitted is null ? null
                    : Conversions.GetOrAdd(property, static input => JsonConversionContract.For(input.PropertyType, input))
                        .Read(JsonSerializer.SerializeToElement(admitted), property.PropertyType, report));
            }
            catch (Exception error) when (error is JsonException or NotSupportedException)
            {
                return Fault("hosted.input-invalid", $"{type.Name}'s input '{key}' cannot be read as {property.PropertyType.Name}: {error.Message}");
            }
        }
        return null;
    }

    // An input is a public settable property with ActivityInputAttribute, on the property or on the same-named declaration of a
    // base class, keyed by the attribute's Key or else the property name: as the CLR scanner and type registration read it.
    private static IReadOnlyDictionary<string, PropertyInfo> Discover(Type type)
    {
        var inputs = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.SetMethod is not { IsPublic: true } || FindAttribute(property) is not { } attribute) continue;
            // Reading the input's type loads it, so a type in an assembly that is not deployed fails here, where the activity
            // is refused, rather than when a run sets the input.
            _ = property.PropertyType;
            inputs.TryAdd(attribute.Key ?? property.Name, property);
        }
        return inputs;
    }

    // As the input hydrator before the kernel read it: a nullable value type, or a reference type whose setter is not
    // annotated non-null. A NullabilityInfoContext is not thread-safe, so each property gets its own.
    private static bool AcceptsNullValue(PropertyInfo property) =>
        Nullable.GetUnderlyingType(property.PropertyType) is not null ||
        !property.PropertyType.IsValueType && new NullabilityInfoContext().Create(property).WriteState is not NullabilityState.NotNull;

    internal static ActivityInputAttribute? FindAttribute(PropertyInfo property)
    {
        for (var declaring = property.DeclaringType; declaring is not null; declaring = declaring.BaseType)
            if (declaring.GetProperty(property.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    ?.GetCustomAttribute<ActivityInputAttribute>(inherit: false) is { } attribute)
                return attribute;
        return null;
    }

    private static Native.Transition Fault(string code, string message) =>
        new(Native.TransitionKind.Fault, Fault: new Native.ActivityFault(code, message));
}

/// <summary>What an installed activity needs that a kernel host does not run yet.</summary>
internal enum InstalledActivityGap
{
    Waits,
    StructureInput,
    CredentialInput,
}
