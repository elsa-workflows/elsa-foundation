using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Contracts = Elsa.Activities;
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
internal sealed class RegisteredLeafInvocation
{
    /// <summary>The most bytes the actor foundation takes in one event. A larger one would fail the turn without a reason the user can read.</summary>
    private const int MaxEventBytes = 16_621_568;

    private static readonly ConcurrentDictionary<PropertyInfo, JsonConversionContract> Conversions = new();
    private static readonly ConcurrentDictionary<Type, IReadOnlyDictionary<string, PropertyInfo>> InputProperties = new();
    private static readonly ConcurrentDictionary<Type, IReadOnlyDictionary<string, PropertyInfo>> RegisteredInputProperties = new();
    private static readonly ConcurrentDictionary<PropertyInfo, bool> AcceptsNull = new();
    private static readonly JsonElement ExplicitJsonNull = JsonSerializer.SerializeToElement<object?>(null);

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
        _ => throw new ArgumentOutOfRangeException(nameof(gap), gap, "No description for this installed-activity gap."),
    };

    // A trigger waits for its stimulus; a stateful activity suspends. A structure input is read from the same attributes the
    // CLR scanner reads to build the activity's contract. A connection input runs (#6396): its value is a reference with no
    // secret, and the activity resolves the connection itself through the services of its run's scope. A credential input
    // runs (spec 1263): its secret reference is resolved by this runner each time the activity runs. A type whose members cannot be reflected
    // (a property type in an assembly that is not deployed) is left out of the toolbox scan, and refused at publish and at run.
    private static (InstalledActivityGap? Gap, Exception? Unloadable) Inspect(Type type)
    {
        try { return (ReadGap(type), null); }
        catch (Exception error) when (error is TypeLoadException or FileNotFoundException or FileLoadException or ReflectionTypeLoadException or BadImageFormatException)
        {
            return (null, error);
        }
    }

    private static InstalledActivityGap? ReadGap(Type type)
    {
        if (typeof(IStatefulActivity).IsAssignableFrom(type) || type.IsDefined(typeof(TriggerActivityAttribute), inherit: false))
            return InstalledActivityGap.Waits;
        if (type.IsDefined(typeof(ActivityStructureAttribute), inherit: false) || type.IsDefined(typeof(ActivityChildSlotAttribute), inherit: false))
            return InstalledActivityGap.StructureInput;
        // Read here so that an input type in an assembly that is not deployed refuses the activity, not a run that sets it.
        InputProperties.GetOrAdd(type, Discover);
        return null;
    }

    /// <summary>Runs one activation of an installed activity with services from <paramref name="services"/>.</summary>
    /// <remarks>
    /// #6396: what the activity revealed from a secret while it ran (a connection's credentials) is registered with the
    /// scope's <see cref="IRuntimeSecretMask"/> under its invocation. The fault text this host records is masked with it,
    /// whether the activity returned the fault or threw while it ran or was disposed, and the values are released when the
    /// activation ends. <paramref name="appliesConnections"/> says whether the host applies its tenant's connections to
    /// this run; when it does not, the scope's <see cref="Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission"/> is
    /// closed, so a connection applicator refuses any connection, and an activity whose connection input is bound faults
    /// before any input is set or it runs. The invocation cannot resolve another tenant's
    /// connection, as a protected HTTP job declines one. Spec 1260: both refusals fault the step with
    /// <see cref="Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission.NotAdmittedCode"/>; an applicator's
    /// refusal the activity throws keeps that code and its message.
    /// </remarks>
    public ValueTask<Native.Transition> RunAsync(IServiceProvider services, Native.NativeHostedCall call, CancellationToken cancellationToken,
        bool appliesConnections = true, string? secretTenant = null) =>
        RunCoreAsync(services, call, dispose: null, cancellationToken, appliesConnections, secretTenant);

    /// <summary>
    /// Runs one activation with services from <paramref name="scope"/>. Its outcome is masked before the scope is disposed,
    /// and what a scoped service throws while the scope is disposed is masked as the activity's own exception is; a scope
    /// that ends releases the revealed values with it.
    /// </summary>
    public ValueTask<Native.Transition> RunInScopeAsync(AsyncServiceScope scope, Native.NativeHostedCall call, CancellationToken cancellationToken,
        bool appliesConnections, string? secretTenant = null) =>
        RunCoreAsync(scope.ServiceProvider, call, scope.DisposeAsync, cancellationToken, appliesConnections, secretTenant);

    private async ValueTask<Native.Transition> RunCoreAsync(IServiceProvider services, Native.NativeHostedCall call, Func<ValueTask>? dispose,
        CancellationToken cancellationToken, bool appliesConnections, string? secretTenant)
    {
        // The occurrence is the node at its iteration path, which a replay keeps; Native's frame ids it does not. Its
        // attempt ids are named after it, as before the kernel.
        var invocation = string.IsNullOrEmpty(call.IterationPath) ? call.Node : $"{call.Node}@{call.IterationPath}";
        // Resolved before anything the activity uses, so the scope disposes it last: a service that fails while the scope
        // is disposed fails while the mask still holds what the activity revealed.
        var mask = services.GetService<IRuntimeSecretMask>();
        // Closed before the activity is created, so a connection applicator in this scope refuses every connection,
        // whether the reference came from a bound input or the activity built it itself.
        var admission = services.GetService<Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission>();
        admission?.BeginInvocation(invocation);
        if (!appliesConnections) admission?.Close();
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
                    transition = Masked(await RunUnmaskedAsync(services, call, invocation, appliesConnections, secretTenant, mask, cancellationToken), mask, invocation);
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
            try
            {
                // A scope that ended released the values with it, and a mask it disposed is not used again.
                if (!scopeEnded) mask?.Release(invocation);
            }
            finally
            {
                admission?.EndInvocation();
            }
        }
    }

    private static Native.Transition MaskedFault(Exception error, IRuntimeSecretMask mask, string invocation)
    {
        var cause = error is TargetInvocationException { InnerException: { } inner } ? inner : error;
        var message = mask.Mask(invocation, cause.GetType().FullName + ": " + cause.Message);
        return Fault("exception", message[..Math.Min(message.Length, 2048)]);
    }

    private async ValueTask<Native.Transition> RunUnmaskedAsync(IServiceProvider services, Native.NativeHostedCall call, string invocation,
        bool appliesConnections, string? secretTenant, IRuntimeSecretMask? mask, CancellationToken cancellationToken)
    {
        using var variables = call.InvocationVariables is { } variableState ? new VariableActivation(variableState) : null;
        using var state = call.ActivationWorkflowState is { } invocationState ? new WorkflowStateActivation(invocationState) : null;
        if (state is not null && (call.ProtectedInputs.Count > 0 || call.Secrets.Count > 0))
            return Fault(WorkflowStateActivation.RefusedCode, "This invocation cannot use workflow state with protected inputs.");
        try
        {
            var transition = await RunActivityAsync(services, state, variables, call, invocation, appliesConnections, secretTenant, mask, cancellationToken);
            if (InvocationRefusal(state, variables) is { } refusal) return refusal;
            if (state is not null && mask?.HasRegistrations(invocation) == true)
                return Fault(WorkflowStateActivation.RefusedCode, "This invocation cannot commit workflow state after reading a protected value.");
            return transition;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested && InvocationRefusal(state, variables) is { } refusal)
        {
            return refusal;
        }
    }

    internal static Native.NativeWarning ToNative(ExecutionWarning warning) =>
        new(warning.Code, warning.Message, warning.Severity == ExecutionWarningSeverity.Information, warning.Details);

    private static Native.Transition? InvocationRefusal(WorkflowStateActivation? state, VariableActivation? variables)
    {
        if (variables?.Refusal is { } variableRefusal) return Fault(Native.INativeStepState.RefusedCode, variableRefusal);
        return state?.Refusal is { } stateRefusal ? Fault(WorkflowStateActivation.RefusedCode, stateRefusal) : null;
    }

    private async ValueTask<Native.Transition> RunActivityAsync(IServiceProvider services, WorkflowStateActivation? state,
        VariableActivation? variables, Native.NativeHostedCall call, string invocation, bool appliesConnections, string? secretTenant,
        IRuntimeSecretMask? mask, CancellationToken cancellationToken)
    {
        // Settings are available to a registration that requests variables even when this invocation has no access plan.
        using var activation = state is not null || variables is not null || call.UsesInvocationVariables ||
                               call.UsesScripts || call.UsesInvocationIdentity
            ? new RegisteredActivationServices(services, state, variables, call)
            : null;
        var registration = call.ActivationRegistration as Contracts.ActivityRegistration;
        // Only standalone, unpinned fixtures supply their own factory. A mapped call keeps the registration used at admission.
        var fixtureFactory = call.CreateActivity;
        if (registration is null && (call.PinnedVersion is not null || fixtureFactory is null))
            return Fault("hosted.unavailable", call.PinnedVersion is { } pin
                ? $"Install a compatible registration for {call.Activity} at pinned version {pin}."
                : $"{call.Activity} is an activity this host does not know. Remove the node, or replace it with an activity this host runs.");

        if (registration is { FactoryBindsDeclaredImplementation: false, ImplementationType: { } declaredType })
        {
            var modern = RegisteredInputProperties.GetOrAdd(declaredType, DiscoverRegistered);
            var legacy = InputProperties.GetOrAdd(declaredType, Discover);
            if (call.Inputs.Select(input => input.Key).FirstOrDefault(key =>
                    modern.TryGetValue(key, out var member) && HasMemberConversion(member) ||
                    legacy.TryGetValue(key, out member) && HasMemberConversion(member)) is { } unbound)
                return UnboundInputConversion(unbound);
        }

        var provider = activation ?? services;
        var implementation = registration is null ? fixtureFactory!(provider) : registration.Create(provider);
        var activity = implementation is LegacyActivitySource.LegacyImplementation adapter ? (object)adapter.Activity : implementation;
        var type = activity.GetType();
        try
        {
            var properties = activity is Contracts.IActivityImplementation
                ? RegisteredInputProperties.GetOrAdd(type, DiscoverRegistered)
                : InputProperties.GetOrAdd(type, Discover);
            // Checked on the type the host created before hydration.
            // Spec 1260: the same code and message a connection applicator refuses with for a closed admission.
            if (!appliesConnections && BoundConnection(properties, call) is { } connection)
                return NotAdmitted(type, connection);
            if (registration is { FactoryBindsDeclaredImplementation: true, BindingImplementationType: null, ImplementationType: { } expected } &&
                type != expected)
                return Fault("hosted.input-conversion-unbound", $"The registration for '{call.Activity}' did not create its declared implementation.");
            if (registration is { FactoryBindsDeclaredImplementation: false } &&
                call.Inputs.Select(input => input.Key).FirstOrDefault(key =>
                    properties.TryGetValue(key, out var member) && HasMemberConversion(member)) is { } unbound)
                return UnboundInputConversion(unbound);
            if (Hydrate(activity, properties, call, registration) is { } invalid) return invalid;
            if (call.Secrets.Count > 0 &&
                await SetSecretsAsync(activity, properties, call, services, mask, invocation, secretTenant, cancellationToken) is { } unresolved)
                return unresolved;
            if (activity is Contracts.IActivity registered)
                return await RunRegisteredAsync(registered, services, call, cancellationToken);
            if (activity is Contracts.IStatefulActivity waiting && call.WaitCallback is { } callback)
                return await RunWaitingAsync(waiting, services, call, callback, cancellationToken);
            if (activity is not IActivity legacy)
                return Fault("hosted.unavailable", $"'{call.Activity}' did not create an activity leaf.");
            var context = new ActivityExecutionContext(call.Instance, invocation,
                $"{invocation}:attempt:{call.Attempt.ToString(CultureInfo.InvariantCulture)}", call.Node,
                cancellationToken, triggerPayload: null, triggerNodeId: null, operationKey: call.EffectKey, targetOperationKey: null)
            {
                // Spec 1232: an activity that evaluates a script itself passes the workflow's policy on.
                UndefinedAsNull = call.UndefinedAsNull,
            };
            if (state is not null) context = context.WithWorkflowState(state);
            return await legacy.ExecuteAsync(context) switch
            {
                IActivityCompletionTransition done when call.UsesScripts => done.Selection.IsUnspecified
                    ? new Native.Transition(Native.TransitionKind.Complete, Result(done))
                    : Native.Transition.Selecting(Result(done), done.Selection.ResolveNames()),
                // The kernel routes one outcome per completion. A selection of several, or of none (spec 1208), has no
                // kernel form yet, so it faults here instead of quietly taking one branch.
                IActivityCompletionTransition { Selection: var selection } done => selection.ResolveNames() is [var outcome]
                    ? new Native.Transition(Native.TransitionKind.Complete, Result(done), outcome)
                        { HasExplicitNullResult = done.Result is JsonElement { ValueKind: JsonValueKind.Null } }
                    : Fault("hosted.selection-unsupported",
                        $"{type.Name} finished with {(selection.IsEmpty ? "no outcome" : "multiple outcomes")}, and this host routes exactly one outcome per completion."),
                IActivityFaultTransition { Fault: var fault } => new(Native.TransitionKind.Fault,
                    Fault: new Native.ActivityFault(fault.Code, fault.Message) { Category = fault.Category, FaultType = fault.FaultType }),
                IActivityCancellationTransition { Reason: var reason } => new Native.Transition(Native.TransitionKind.Cancel, Outcome: "Cancelled",
                    Fault: new Native.ActivityFault("cancelled", reason)),
                var other => Fault("hosted.suspend-unsupported",
                    $"{type.Name} ended in {other.Kind}, which installed activities cannot do on this host yet. Let it finish when it runs."),
            };
        }
        finally
        {
            activation?.Dispose();
            switch (activity)
            {
                case IAsyncDisposable disposable: await disposable.DisposeAsync(); break;
                case IDisposable disposable: disposable.Dispose(); break;
            }
        }
    }

    private static async ValueTask<Native.Transition> RunRegisteredAsync(Contracts.IActivity activity, IServiceProvider services, Native.NativeHostedCall call,
        CancellationToken cancellationToken)
    {
        var transition = await activity.ExecuteAsync(RegisteredContext(call, cancellationToken));
        return Translate(transition, call, services.GetService<Contracts.ActivityKeyRegistry>());
    }

    private static async ValueTask<Native.Transition> RunWaitingAsync(Contracts.IStatefulActivity activity, IServiceProvider services,
        Native.NativeHostedCall call, Native.RegisteredWaitCallback callback, CancellationToken cancellationToken)
    {
        var context = RegisteredContext(call, cancellationToken);
        var payload = callback.Payload is not null || callback.IsTriggerDelivery
            ? JsonSerializer.SerializeToElement(callback.Payload)
            : (JsonElement?)null;
        try
        {
            if (callback.State is null)
            {
                if (callback.Cancelled) return Fault("hosted.state-invalid", $"'{call.Activity}' has no waiting checkpoint to cancel.");
                return Translate(await activity.ExecuteAsync(context, payload), call,
                    services.GetService<Contracts.ActivityKeyRegistry>(), activity.StateVersion);
            }

            JsonElement state;
            if (callback.State is JsonObject envelope && envelope["version"] is JsonValue version &&
                version.TryGetValue<int>(out var storedVersion) && envelope.ContainsKey("state"))
            {
                var saved = JsonSerializer.SerializeToElement(envelope["state"]);
                state = storedVersion == activity.StateVersion ? saved : activity.MigrateState(storedVersion, saved);
            }
            else
                return Fault("hosted.state-invalid", $"'{call.Activity}' has an invalid waiting checkpoint.");

            var transition = callback.Cancelled
                ? await activity.OnCancelled(context, state) ?? new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Complete)
                : await activity.ResumeAsync(context, state, payload);
            return Translate(transition, call, services.GetService<Contracts.ActivityKeyRegistry>(), activity.StateVersion);
        }
        catch (Contracts.ActivityStateVersionException unsupported)
        {
            return Fault(unsupported.Fault.Code, unsupported.Fault.Message);
        }
    }

    private static Contracts.ActivityExecutionContext RegisteredContext(Native.NativeHostedCall call, CancellationToken cancellationToken) =>
        new(call.Instance, call.Node, call.IterationPath, call.Attempt, call.EffectKey, cancellationToken);

    private static Native.Transition Translate(Contracts.ActivityTransition transition, Native.NativeHostedCall call,
        Contracts.ActivityKeyRegistry? keys, int? stateVersion = null)
    {
        var suspend = transition.Kind == Contracts.ActivityTransitionKind.Suspend;
        if (suspend && (stateVersion is null || transition.State is null || transition.Waits is null or []) ||
            !suspend && transition.Waits is { Count: > 0 } ||
            transition.Effects is { Count: > 0 } && transition.Kind is not (Contracts.ActivityTransitionKind.Complete or Contracts.ActivityTransitionKind.Suspend))
            return Fault("hosted.transition-invalid", $"'{call.Activity}' returned incompatible effects, waits or state.");

        var effects = new List<Native.Effect>();
        var projectedRunIds = new HashSet<string>(StringComparer.Ordinal);
        if (transition.Effects is { Count: > 0 } returned)
        {
            if (returned.All(effect => effect is Contracts.Effect.BodyExit) && !suspend)
            {
                var selection = returned.Cast<Contracts.Effect.BodyExit>().ToArray();
                var computed = selection[0].ComputedSelection;
                var source = computed is { } json ? new Native.ComputedExit(json.GetRawText(), $"'{call.Node}'") : null;
                effects.Add(new Native.ExitEffect([.. selection.Select(exit => exit.Outcome)], source));
            }
            else foreach (var effect in returned)
            {
                switch (effect)
                {
                    case Contracts.Effect.Publication publication:
                        if (Owned(publication.Key) is null || publication.Starts is not null && Owned(publication.Starts.Key) is null) return WrongPrefix();
                        if (publication.Starts is not null && !FitsLabel(publication.Starts.CorrelationId))
                            return Fault("workflow.label.refused", $"'{call.Activity}' publishes a correlation id that is longer than {Native.NativeLabels.MaxValueBytes} bytes or is not valid text.");
                        var published = new Native.PublishKeyEffect(publication.Key, ToNode(publication.Payload), publication.LocalOnly)
                        {
                            Starts = publication.Starts is { } start ? (start.Key, start.CorrelationId) : null
                        };
                        if (!published.Publications().All(item => FitsEvent(item.Payload)))
                            return Fault("event.payload-too-large", $"'{call.Activity}' publishes a payload that is too large. An event holds at most {MaxEventBytes:N0} bytes, correlation id included.");
                        effects.Add(published);
                        break;
                    case Contracts.Effect.DetachedRun detached:
                        if (!TryReadRun(detached.Request, call, out var child))
                            return Fault("hosted.workflow-reference-refused", $"'{call.Activity}' must start a workflow through a declared workflow-reference input.");
                        if (detached.RunIdResultMember is { } member &&
                            (suspend || transition.Result?.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(member) ||
                             member.Length > 256 || member.Contains('.') || !projectedRunIds.Add(member)))
                            return Fault("hosted.transition-invalid", $"'{call.Activity}' must project each detached child ID into a distinct top-level completion result member.");
                        effects.Add(new Native.DispatchEffect(child.Workflow, child.Input, child.Mode)
                        {
                            ReferenceInput = child.ReferenceInput,
                            CorrelationId = child.CorrelationId,
                            RunIdResultMember = detached.RunIdResultMember
                        });
                        break;
                    case Contracts.Effect.BackgroundWork work when !string.IsNullOrWhiteSpace(work.Name):
                        effects.Add(new Native.DetachedRegisteredWorkEffect(work.Name, ToNode(work.Arguments)));
                        break;
                    case Contracts.Effect.Response response:
                        effects.Add(new Native.RegisteredResponseEffect(ToNode(response.Item)));
                        break;
                    default:
                        return Fault("hosted.transition-invalid", $"'{call.Activity}' returned an effect this activation cannot apply.");
                }
            }
        }

        if (suspend)
        {
            var waits = new List<Native.Trigger>();
            foreach (var wait in transition.Waits!)
            {
                switch (wait)
                {
                    case Contracts.Wait.Event keyed:
                        if (Owned(keyed.Key) is not { } registration) return WrongPrefix();
                        waits.Add(new Native.KeyTrigger(keyed.Key, keyed.MatchStamp, registration.AllowsTestDelivery,
                            registration.TracksResumption, keyed.MatchDeadline));
                        break;
                    case Contracts.Wait.Delay delay when delay.Duration >= TimeSpan.Zero:
                        waits.Add(new Native.TimerTrigger((long)delay.Duration.TotalMilliseconds));
                        break;
                    case Contracts.Wait.Deadline deadline:
                        waits.Add(new Native.TimerTrigger(0) { DueAt = deadline.Instant.ToUnixTimeMilliseconds() });
                        break;
                    case Contracts.Wait.Work work when !string.IsNullOrWhiteSpace(work.Name) &&
                                                       (work.Timeout is null || work.Timeout > TimeSpan.Zero):
                        string? openingPrefix = null;
                        if (work.OpensTrackedWait)
                        {
                            if (transition.Waits!.Count != 1 || call.KeyPrefix is not { } prefix ||
                                Owned(prefix + ":work") is not { TracksResumption: true })
                                return Fault("hosted.transition-invalid", $"'{call.Activity}' must open a single tracked wait in its own registered namespace.");
                            openingPrefix = prefix + ":";
                        }
                        waits.Add(new Native.RegisteredWorkTrigger(work.Name, ToNode(work.Arguments), work.Timeout, openingPrefix));
                        break;
                    case Contracts.Wait.Run run:
                        if (!TryReadRun(run.Request, call, out var child))
                            return Fault("hosted.workflow-reference-refused", $"'{call.Activity}' must start a workflow through a declared workflow-reference input.");
                        waits.Add(child);
                        break;
                    default:
                        return Fault("hosted.transition-invalid", $"'{call.Activity}' returned a wait this activation cannot apply.");
                }
            }
            return new(Native.TransitionKind.Suspend, State: new JsonObject
            {
                ["version"] = stateVersion!.Value,
                ["state"] = ToNode(transition.State)
            }, Triggers: waits, Effects: effects);
        }

        if (transition.Kind == Contracts.ActivityTransitionKind.Complete)
        {
            var result = ToNode(transition.Result);
            var completed = transition.Outcomes is { } outcomes
                ? Native.Transition.Selecting(result, outcomes)
                : new Native.Transition(Native.TransitionKind.Complete, result, transition.Outcome ?? "Done");
            return completed with
            {
                Effects = effects.Count == 0 ? null : effects,
                HasExplicitNullResult = transition.Result is { ValueKind: JsonValueKind.Null }
            };
        }
        var fault = transition.Fault is { } failure
            ? new Native.ActivityFault(failure.Code, failure.Message) { Category = failure.Category, FaultType = failure.FaultType }
            : null;
        return transition.Kind switch
        {
            Contracts.ActivityTransitionKind.Fault => new(Native.TransitionKind.Fault, Fault: fault),
            Contracts.ActivityTransitionKind.Cancel => new(Native.TransitionKind.Cancel, Outcome: "Cancelled", Fault: fault),
            _ => Fault("hosted.suspend-unsupported", $"'{call.Activity}' did not finish when it ran.")
        };

        Contracts.ActivityKeyNamespace? Owned(string key) =>
            keys?.FindOwned(key, call.KeyPrefix);

        Native.Transition WrongPrefix() =>
            Fault("hosted.key-prefix-refused", $"'{call.Activity}' can use only its registered event-key prefix.");
    }

    private static JsonNode? ToNode(JsonElement? value) => value is { } json ? JsonNode.Parse(json.GetRawText()) : null;

    private static bool FitsEvent(string? payload) =>
        payload is null || System.Text.Encoding.UTF8.GetByteCount(payload) <= MaxEventBytes;

    private static bool FitsLabel(string value) =>
        System.Text.Encoding.UTF8.GetByteCount(value) <= Native.NativeLabels.MaxValueBytes &&
        System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(value)) == value;

    private static bool TryReadRun(Contracts.RunRequest request, Native.NativeHostedCall call, out Native.ChildTrigger child)
    {
        child = null!;
        if (string.IsNullOrWhiteSpace(request.Workflow) ||
            request.Input?.ValueKind is not (null or JsonValueKind.Null or JsonValueKind.Object)) return false;
        var definition = request.Workflow.Trim();
        var reference = call.WorkflowReferenceInputs.FirstOrDefault(key =>
            call.Inputs[key] is JsonValue value && value.TryGetValue<string>(out var supplied) && supplied?.Trim() == definition);
        if (reference is null) return false;
        var correlation = request.CorrelationId?.Trim();
        if (correlation is { Length: > 0 } && !FitsLabel(correlation)) return false;
        // The publishing host resolves the effective mode from the exact selected child before staging its start.
        child = new(definition, ToNode(request.Input), Native.Modes.Balanced)
        {
            ReferenceInput = reference,
            CorrelationId = string.IsNullOrEmpty(correlation) ? null : correlation
        };
        return true;
    }

    /// <summary>A credential input takes a secret, and the host composes no secret resolver or no secret mask (spec 1263).</summary>
    public const string SecretUnavailableCode = "hosted.secret-unavailable";

    /// <summary>A credential input takes a secret of this host, and the run belongs to no tenant the host resolves secrets for.</summary>
    public const string SecretNotAdmittedCode = "hosted.secret-not-admitted";

    /// <summary>The host's secret store did not resolve a credential input's secret; the message names its failure code.</summary>
    public const string SecretUnresolvedCode = "hosted.secret-unresolved";

    // Spec 1263: each credential input bound to a secret gets the secret's current value, resolved now, under the tenant whose
    // secrets this run may read (the one whose connections it gets), and registered with the mask before it is set, so the
    // fault this host records is masked. A message names the input and a code, never a value or the store's error text.
    private static async ValueTask<Native.Transition?> SetSecretsAsync(object activity, IReadOnlyDictionary<string, PropertyInfo> properties, Native.NativeHostedCall call,
        IServiceProvider services, IRuntimeSecretMask? mask, string invocation, string? tenant, CancellationToken cancellationToken)
    {
        var type = activity.GetType();
        var secrets = call.Secrets.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToList();
        // Every key is checked before any secret is resolved, so a stale key costs no store call.
        foreach (var (key, _) in secrets)
            if (!properties.TryGetValue(key, out var candidate) ||
                (activity is Contracts.IActivityImplementation
                    ? candidate.GetCustomAttribute<Contracts.ActivityInputAttribute>()?.IsCredential != true
                    : FindAttribute(candidate)?.IsCredential != true))
                return Fault("hosted.input-unknown", $"{type.Name} has no credential input '{key}'. Republish the workflow against the installed activity.");
        foreach (var (key, reference) in secrets)
        {
            var property = properties[key];
            if (services.GetService<IRuntimeSecretResolver>() is not { } resolver || mask is null)
                return Fault(SecretUnavailableCode,
                    mask is null
                        ? $"{type.Name}'s credential input '{key}' takes a secret, and this host composes no secret mask, so the secret could leak into a fault. Compose one, or unbind the input."
                        : $"{type.Name}'s credential input '{key}' takes a secret, and this host composes no secret store. Compose one, or unbind the input.");
            if (tenant is null)
                return Fault(SecretNotAdmittedCode,
                    $"{type.Name}'s credential input '{key}' takes a secret of this host, and this run does not belong to the host's tenant, so the secret is not resolved.");
            var resolution = await resolver.ResolveAsync(new RuntimeSecretResolutionRequest(tenant,
                new Elsa.Workflows.Runtime.Core.Models.RuntimeSecretReference(reference.Name, reference.TypeName, reference.Scope)), cancellationToken);
            if (!resolution.Succeeded || resolution.Value is not { } value)
                return Fault(SecretUnresolvedCode, $"{type.Name}'s credential input '{key}' was not resolved: {resolution.FailureCode}.");
            mask.Register(invocation, reference.Name, value);
            try
            {
                property.SetValue(activity, Conversions.GetOrAdd(property, static input => JsonConversionContract.For(input.PropertyType, input))
                    .Read(JsonSerializer.SerializeToElement(value), property.PropertyType, report: null));
            }
            // The conversion's own message could quote the value, so it is not passed on.
            catch (Exception error) when (error is JsonException or NotSupportedException or InvalidOperationException or FormatException)
            {
                return Fault("hosted.input-invalid", $"{type.Name}'s credential input '{key}' cannot hold its secret as {property.PropertyType.Name}.");
            }
        }
        return null;
    }

    // The key of the first connection input of type the call binds to a value, or null.
    private static string? BoundConnection(IReadOnlyDictionary<string, PropertyInfo> properties, Native.NativeHostedCall call) =>
        call.Inputs.Where(input => input.Value is not null).Select(input => input.Key)
            .FirstOrDefault(key => properties.TryGetValue(key, out var property) &&
                (Attribute.IsDefined(property, typeof(ActivityConnectionAttribute), inherit: true) ||
                 Attribute.IsDefined(property, typeof(Contracts.ActivityConnectionAttribute), inherit: true)));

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

    internal static string? AdapterBindingRefusal(Type declaration, Type invocationType)
    {
        var declared = InputProperties.GetOrAdd(declaration, Discover);
        var bound = RegisteredInputProperties.GetOrAdd(invocationType, DiscoverRegistered);
        foreach (var (key, member) in declared)
        {
            if (!HasMemberConversion(member)) continue;
            if (!bound.TryGetValue(key, out var actual) || actual.PropertyType != member.PropertyType ||
                !Equals(member.GetCustomAttribute<JsonConversionAttribute>(inherit: true), actual.GetCustomAttribute<JsonConversionAttribute>(inherit: true)) ||
                !Equals(member.GetCustomAttribute<JsonConverterAttribute>(inherit: true), actual.GetCustomAttribute<JsonConverterAttribute>(inherit: true)))
                return $"Input '{key}' has a member conversion that the declared invocation does not preserve.";
        }
        return null;
    }

    private static bool HasMemberConversion(PropertyInfo property) =>
        property.IsDefined(typeof(JsonConversionAttribute), inherit: true) ||
        property.IsDefined(typeof(JsonConverterAttribute), inherit: true);

    private static Native.Transition UnboundInputConversion(string key) =>
        Fault("hosted.input-conversion-unbound", $"Input '{key}' has member conversion without a class-bound factory.");

    private static Native.Transition? Hydrate(object activity, IReadOnlyDictionary<string, PropertyInfo> properties,
        Native.NativeHostedCall call, Contracts.ActivityRegistration? registration)
    {
        var type = activity.GetType();
        foreach (var (key, value) in call.Inputs)
        {
            if (!properties.TryGetValue(key, out var property))
                return Fault("hosted.input-unknown", $"{type.Name} has no input '{key}'. Republish the workflow against the installed activity.");
            PropertyInfo? conversionMember;
            if (registration is { FactoryBindsDeclaredImplementation: false })
                conversionMember = null;
            else
                conversionMember = registration?.BindingImplementationType is not null
                    ? registration.FindInputMember(key)
                    : property;
            var hasMemberConverter = conversionMember?.IsDefined(typeof(JsonConverterAttribute), inherit: true) == true;
            var admitted = value;
            // A nullable JSON element distinguishes an unbound CLR slot from a bound JSON null.
            if (admitted is null && property.PropertyType == typeof(JsonElement?))
            {
                property.SetValue(activity, ExplicitJsonNull);
                continue;
            }
            if (admitted is null && AcceptsNull.GetOrAdd(property, AcceptsNullValue))
            {
                property.SetValue(activity, null);
                continue;
            }
            // Spec 1207 FR-012 (#6795): a JSON member the input's type does not match is a warning on the step, naming the
            // member's path and the type; with a protected value it names the input only.
            var isProtected = call.ProtectedInputs.Contains(key, StringComparer.Ordinal);
            Action<JsonConversionDiagnostic>? report = call.Warn is not { } warn ? null : diagnostic =>
            {
                var warning = ExecutionWarning.FromJsonConversion(diagnostic.Code, diagnostic.Path, diagnostic.TargetType, diagnostic.Converter, $"args.{key}");
                warn(ToNative((isProtected ? warning.ProtectedForm ?? warning : warning).WithDetail("input", key)));
            };
            try
            {
                var conversion = conversionMember is null ? JsonConversionContract.For(property.PropertyType)
                    : Conversions.GetOrAdd(conversionMember, static input => JsonConversionContract.For(input.PropertyType, input));
                // Spec 1232 (#6794): a null for an input that does not accept null takes the type's default under DefaultOnNull,
                // where it has one, and otherwise faults the activity before it runs.
                if (admitted is null)
                {
                    // A member converter may give JSON null a concrete meaning while its CLR property stays non-nullable.
                    if (hasMemberConverter &&
                        conversion.Read(ExplicitJsonNull, property.PropertyType, report) is { } convertedNull)
                    {
                        property.SetValue(activity, convertedNull);
                        continue;
                    }
                    if (!call.DefaultOnNull || !NullPolicyDefaults.TryGetTypeDefault(property.PropertyType, out var typeDefault))
                        return Fault(Native.NullInputCodes.Refused, $"{Native.NullInputCodes.Refused}: {type.Name}'s input '{key}' does not accept null.");
                    admitted = JsonSerializer.SerializeToNode(typeDefault, property.PropertyType);
                    call.Warn?.Invoke(new Native.NativeWarning(Native.NullInputCodes.Defaulted,
                        $"{type.Name}'s input '{key}' used its type default because DefaultOnNull is enabled.", Information: true));
                }
                // Publishing keeps the authored value, so an enum arrives as the member name the catalog records and Studio
                // offers. The input's own contract reads that, and a conversion or converter the property declares.
                property.SetValue(activity, admitted is null ? null : conversion.Read(JsonSerializer.SerializeToElement(admitted), property.PropertyType, report));
            }
            catch (JsonException error) when (error is IRuntimeFaultClassification { FailureCode: { } code })
            {
                return Fault(code, isProtected ? $"{type.Name}'s protected input '{key}' could not be read." : error.Message);
            }
            catch (JsonConversionException error) when (hasMemberConverter)
            {
                return Fault(error.Code, isProtected ? $"{type.Name}'s protected input '{key}' could not be read." : error.Message);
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

    private static IReadOnlyDictionary<string, PropertyInfo> DiscoverRegistered(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.SetMethod is { IsPublic: true })
            .Select(property => (Property: property, Attribute: property.GetCustomAttribute<Contracts.ActivityInputAttribute>()))
            .Where(input => input.Attribute is not null)
            .ToDictionary(input => input.Attribute!.Key ?? input.Property.Name, input => input.Property, StringComparer.Ordinal);

    // These bound nulls would always be refused by Hydrate. Identify them without activating the CLR activity or
    // running converters so the model can refuse the input before it starts a frame.
    internal static IReadOnlyDictionary<string, string> RequiredNullRefusals(Type activity, Contracts.ActivityDescriptor descriptor,
        bool defaultOnNull)
    {
        if (!descriptor.Inputs.Any(input => input.Required && !input.IsNullable))
            return Native.HostedActivityRef.NoRequiredNullRefusals;
        var properties = RegisteredInputProperties.GetOrAdd(activity, DiscoverRegistered);
        return descriptor.Inputs.Where(input => input.Required && !input.IsNullable &&
                properties.GetValueOrDefault(input.Key) is { } property && !AcceptsNull.GetOrAdd(property, AcceptsNullValue) &&
                !property.IsDefined(typeof(JsonConverterAttribute), inherit: true) &&
                (!defaultOnNull || !NullPolicyDefaults.TryGetTypeDefault(property.PropertyType, out _)))
            .OrderBy(input => input.Key, StringComparer.Ordinal)
            .ToDictionary(input => input.Key, input => $"{activity.Name}'s input '{input.Key}'", StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether the class declares an input that does not accept null, and its type. A member converter may give null a meaning,
    /// so an input that has one is not refused here.
    /// </summary>
    internal static bool RefusesNull(Type activity, string key, [NotNullWhen(true)] out Type? type)
    {
        type = null;
        if (!RegisteredInputProperties.GetOrAdd(activity, DiscoverRegistered).TryGetValue(key, out var property) &&
            !InputProperties.GetOrAdd(activity, Discover).TryGetValue(key, out property) ||
            property.IsDefined(typeof(JsonConverterAttribute), inherit: true) || AcceptsNull.GetOrAdd(property, AcceptsNullValue))
            return false;
        type = property.PropertyType;
        return true;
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
}
