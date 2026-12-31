using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Activities = Elsa.Activities;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Serving;

/// <summary>
/// The .NET activities a host or module installs, run on the engine: each registered leaf that runs once and finishes, or
/// waits. A run creates the activity from the scope's services, sets its inputs by their keys, runs it
/// and answers with its result as JSON. Each input is read, and the result written, with the JSON conversion its own
/// property or type declares (<see cref="JsonConversionContract"/>), so that an enum authored by
/// its member's name sets the input and the contract's result paths read the result. A shell that registers no types
/// installs none.
/// </summary>
internal sealed class RegisteredLeafInvocation
{
    /// <summary>The most bytes the workflow engine takes in one event. A larger one would fail the turn without a reason the user can read.</summary>
    private const int MaxEventBytes = 16_621_568;

    private static readonly ConcurrentDictionary<Type, Inputs> ClassInputs = new();
    private static readonly ConditionalWeakTable<Activities.ActivityRegistration, Inputs> SourceInputs = new();
    private static readonly JsonElement ExplicitJsonNull = JsonSerializer.SerializeToElement<object?>(null);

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
        // The occurrence is the node at its iteration path, which a replay keeps; Native's frame ids it does not. It
        // names the invocation for the connection admission and the secret mask.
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
        if (call.ActivationRegistration is not Activities.ActivityRegistration registration)
            return Fault("hosted.unavailable", $"Install a compatible registration for {call.Activity} at pinned version {call.PinnedVersion}.");

        var inputs = InputsOf(registration);
        // A class has its object before its inputs. Without one the values come first, and the factory takes them.
        var target = registration.ImplementationType is null
            ? new InputTarget(null, new Dictionary<string, object?>(call.Inputs.Count, StringComparer.Ordinal))
            : new InputTarget(registration.Create(activation ?? services), null);
        var activity = target.Activity;
        try
        {
            // Checked before any input is set.
            // Spec 1260: the same code and message a connection applicator refuses with for a closed admission.
            if (!appliesConnections && BoundConnection(inputs, call) is { } connection)
                return NotAdmitted(inputs, connection);
            if (SetInputs(target, inputs, call) is { } invalid) return invalid;
            if (call.Secrets.Count > 0 &&
                await SetSecretsAsync(target, inputs, call, services, mask, invocation, secretTenant, cancellationToken) is { } unresolved)
                return unresolved;
            activity ??= registration.Create(activation ?? services, new Activities.ActivityInputs(registration.Descriptor, target.Values!));
            if (activity is Activities.IActivity registered)
                return await RunRegisteredAsync(registered, services, call, cancellationToken);
            if (activity is Activities.IStatefulActivity waiting && call.WaitCallback is { } callback)
                return await RunWaitingAsync(waiting, services, call, callback, cancellationToken);
            return Fault("hosted.unavailable", $"'{call.Activity}' did not create an activity leaf.");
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

    private static async ValueTask<Native.Transition> RunRegisteredAsync(Activities.IActivity activity, IServiceProvider services, Native.NativeHostedCall call,
        CancellationToken cancellationToken)
    {
        var transition = await activity.ExecuteAsync(RegisteredContext(call, cancellationToken));
        return Translate(transition, call, services.GetService<Activities.ActivityKeyRegistry>());
    }

    private static async ValueTask<Native.Transition> RunWaitingAsync(Activities.IStatefulActivity activity, IServiceProvider services,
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
                    services.GetService<Activities.ActivityKeyRegistry>(), activity.StateVersion);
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
                ? await activity.OnCancelled(context, state) ?? new Activities.ActivityTransition(Activities.ActivityTransitionKind.Complete)
                : await activity.ResumeAsync(context, state, payload);
            return Translate(transition, call, services.GetService<Activities.ActivityKeyRegistry>(), activity.StateVersion);
        }
        catch (Activities.ActivityStateVersionException unsupported)
        {
            return Fault(unsupported.Fault.Code, unsupported.Fault.Message);
        }
    }

    private static Activities.ActivityExecutionContext RegisteredContext(Native.NativeHostedCall call, CancellationToken cancellationToken) =>
        new(call.Instance, call.Node, call.IterationPath, call.Attempt, call.EffectKey, cancellationToken) { LostAttempts = call.LostAttempts };

    private static Native.Transition Translate(Activities.ActivityTransition transition, Native.NativeHostedCall call,
        Activities.ActivityKeyRegistry? keys, int? stateVersion = null)
    {
        var suspend = transition.Kind == Activities.ActivityTransitionKind.Suspend;
        if (suspend && (stateVersion is null || transition.State is null || transition.Waits is null or []) ||
            !suspend && transition.Waits is { Count: > 0 } ||
            transition.Effects is { Count: > 0 } && transition.Kind is not (Activities.ActivityTransitionKind.Complete or Activities.ActivityTransitionKind.Suspend))
            return Fault("hosted.transition-invalid", $"'{call.Activity}' returned incompatible effects, waits or state.");

        var effects = new List<Native.Effect>();
        var projectedRunIds = new HashSet<string>(StringComparer.Ordinal);
        if (transition.Effects is { Count: > 0 } returned)
        {
            if (returned.All(effect => effect is Activities.Effect.BodyExit) && !suspend)
            {
                var selection = returned.Cast<Activities.Effect.BodyExit>().ToArray();
                var computed = selection[0].ComputedSelection;
                var source = computed is { } json ? new Native.ComputedExit(json.GetRawText(), $"'{call.Node}'") : null;
                effects.Add(new Native.ExitEffect([.. selection.Select(exit => exit.Outcome)], source));
            }
            else foreach (var effect in returned)
            {
                switch (effect)
                {
                    case Activities.Effect.Publication publication:
                        if (Owned(publication.Key) is null || publication.Starts is not null && Owned(publication.Starts.Key) is null) return WrongPrefix();
                        if (publication.Starts is not null && !Native.NativeLabels.Fits(publication.Starts.CorrelationId))
                            return Fault("workflow.label.refused", $"'{call.Activity}' publishes a correlation id that is longer than {Native.NativeLabels.MaxValueBytes} bytes or is not valid text.");
                        var published = new Native.PublishKeyEffect(publication.Key, ToNode(publication.Payload), publication.LocalOnly)
                        {
                            Starts = publication.Starts is { } start ? (start.Key, start.CorrelationId) : null
                        };
                        if (!published.Publications().All(item => FitsEvent(item.Payload)))
                            return Fault("event.payload-too-large", $"'{call.Activity}' publishes a payload that is too large. An event holds at most {MaxEventBytes:N0} bytes, correlation id included.");
                        effects.Add(published);
                        break;
                    case Activities.Effect.DetachedRun detached:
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
                    case Activities.Effect.Job job when !string.IsNullOrWhiteSpace(job.Name) &&
                                                        (job.Timeout is null || job.Timeout > TimeSpan.Zero):
                        effects.Add(new Native.DetachedRegisteredWorkEffect(job.Name, ToNode(job.Arguments), job.Timeout));
                        break;
                    case Activities.Effect.Response response:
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
                    case Activities.Wait.Event keyed:
                        if (Owned(keyed.Key) is not { } registration) return WrongPrefix();
                        waits.Add(new Native.KeyTrigger(keyed.Key, keyed.MatchStamp, registration.AllowsTestDelivery,
                            registration.TracksResumption, keyed.MatchDeadline));
                        break;
                    case Activities.Wait.Delay delay when delay.Duration >= TimeSpan.Zero:
                        waits.Add(new Native.TimerTrigger((long)delay.Duration.TotalMilliseconds));
                        break;
                    case Activities.Wait.Deadline deadline:
                        waits.Add(new Native.TimerTrigger(0) { DueAt = deadline.Instant.ToUnixTimeMilliseconds() });
                        break;
                    case Activities.Wait.Job job when !string.IsNullOrWhiteSpace(job.Name) &&
                                                      (job.Timeout is null || job.Timeout > TimeSpan.Zero):
                        string? openingPrefix = null;
                        if (job.OpensTrackedWait)
                        {
                            if (transition.Waits!.Count != 1 || call.KeyPrefix is not { } prefix ||
                                Owned(prefix + ":work") is not { TracksResumption: true })
                                return Fault("hosted.transition-invalid", $"'{call.Activity}' must open a single tracked wait in its own registered namespace.");
                            openingPrefix = prefix + ":";
                        }
                        waits.Add(new Native.RegisteredWorkTrigger(job.Name, ToNode(job.Arguments), job.Timeout, openingPrefix));
                        break;
                    case Activities.Wait.Run run:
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

        if (transition.Kind == Activities.ActivityTransitionKind.Complete)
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
            ? new Native.ActivityFault(failure.Code, failure.Message) { Category = failure.Category, FaultType = failure.FaultType, IsRetryable = failure.IsRetryable, IsFinal = failure.IsFinal }
            : null;
        return transition.Kind switch
        {
            Activities.ActivityTransitionKind.Fault => new(Native.TransitionKind.Fault, Fault: fault),
            Activities.ActivityTransitionKind.Cancel => new(Native.TransitionKind.Cancel, Outcome: "Cancelled", Fault: fault),
            _ => Fault("hosted.suspend-unsupported", $"'{call.Activity}' did not finish when it ran.")
        };

        Activities.ActivityKeyNamespace? Owned(string key) =>
            keys?.FindOwned(key, call.KeyPrefix);

        Native.Transition WrongPrefix() =>
            Fault("hosted.key-prefix-refused", $"'{call.Activity}' can use only its registered event-key prefix.");
    }

    private static JsonNode? ToNode(JsonElement? value) => value is { } json ? JsonNode.Parse(json.GetRawText()) : null;

    private static bool FitsEvent(string? payload) =>
        payload is null || System.Text.Encoding.UTF8.GetByteCount(payload) <= MaxEventBytes;

    private static bool TryReadRun(Activities.RunRequest request, Native.NativeHostedCall call, out Native.ChildTrigger child)
    {
        child = null!;
        if (request.Input?.ValueKind is not (null or JsonValueKind.Null or JsonValueKind.Object)) return false;
        // A blank id goes on: the engine refuses it by name, as it does every id that names no published workflow.
        var definition = request.Workflow?.Trim() ?? "";
        var reference = call.WorkflowReferenceInputs.FirstOrDefault(key =>
            call.Inputs[key] is JsonValue value && value.TryGetValue<string>(out var supplied) && supplied?.Trim() == definition);
        if (reference is null) return false;
        var correlation = request.CorrelationId?.Trim();
        if (correlation is { Length: > 0 } && !Native.NativeLabels.Fits(correlation)) return false;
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
    private static async ValueTask<Native.Transition?> SetSecretsAsync(InputTarget target, Inputs inputs, Native.NativeHostedCall call,
        IServiceProvider services, IRuntimeSecretMask? mask, string invocation, string? tenant, CancellationToken cancellationToken)
    {
        var secrets = call.Secrets.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToList();
        // Every key is checked before any secret is resolved, so a stale key costs no store call.
        foreach (var (key, _) in secrets)
            if (!inputs.ByKey.TryGetValue(key, out var candidate) || !candidate.IsCredential)
                return Fault("hosted.input-unknown", $"{inputs.Owner} has no credential input '{key}'. Republish the workflow against the installed activity.");
        foreach (var (key, reference) in secrets)
        {
            var input = inputs.ByKey[key];
            if (mask is null)
                return Fault(SecretUnavailableCode,
                    $"{inputs.Owner}'s credential input '{key}' takes a secret, and this host composes no secret mask, so the secret could leak into a fault. Compose one, or unbind the input.");
            RuntimeSecretResolution resolution;
            try
            {
                if (services.GetService<IRuntimeSecretResolver>() is not { } resolver)
                    return Fault(SecretUnavailableCode,
                        $"{inputs.Owner}'s credential input '{key}' takes a secret, and this host composes no secret store. Compose one, or unbind the input.");
                if (tenant is null)
                    return Fault(SecretNotAdmittedCode,
                        $"{inputs.Owner}'s credential input '{key}' takes a secret of this host, and this run does not belong to the host's tenant, so the secret is not resolved.");
                resolution = await resolver.ResolveAsync(new RuntimeSecretResolutionRequest(tenant,
                    new Elsa.Workflows.Runtime.Core.Models.RuntimeSecretReference(reference.Name, reference.TypeName, reference.Scope)), cancellationToken);
            }
            // What a resolver throws, also while it is constructed, can quote the store's private detail, so none of it is passed on.
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                resolution = RuntimeSecretResolution.Failure("ResolverFailed", isRetryable: false);
            }
            if (!resolution.Succeeded || resolution.Value is not { } value)
                return Fault(SecretUnresolvedCode, $"{inputs.Owner}'s credential input '{key}' was not resolved: {resolution.FailureCode}.");
            mask.Register(invocation, reference.Name, value);
            try
            {
                target.Set(input, input.Conversion.Read(JsonSerializer.SerializeToElement(value), input.Type, report: null));
            }
            // The conversion's own message could quote the value, so it is not passed on.
            catch (Exception error) when (error is JsonException or NotSupportedException or InvalidOperationException or FormatException)
            {
                return Fault("hosted.input-invalid", $"{inputs.Owner}'s credential input '{key}' cannot hold its secret as {input.Type.Name}.");
            }
        }
        return null;
    }

    // The key of the first connection input of type the call binds to a value, or null.
    private static string? BoundConnection(Inputs inputs, Native.NativeHostedCall call) =>
        call.Inputs.Where(input => input.Value is not null).Select(input => input.Key)
            .FirstOrDefault(key => inputs.ByKey.TryGetValue(key, out var input) && input.IsConnection);

    /// <summary>The fault of an installed activity whose connection input is bound in a run the host applies no connections to.</summary>
    private static Native.Transition NotAdmitted(Inputs inputs, string input) =>
        Fault(Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission.NotAdmittedCode,
            Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission.NotAdmittedMessage($"{inputs.Owner}'s connection input '{input}'"));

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

    private static Native.Transition? SetInputs(InputTarget target, Inputs inputs, Native.NativeHostedCall call)
    {
        foreach (var (key, value) in call.Inputs)
        {
            if (!inputs.ByKey.TryGetValue(key, out var input))
                return Fault("hosted.input-unknown", $"{inputs.Owner} has no input '{key}'. Republish the workflow against the installed activity.");
            var admitted = value;
            if (admitted is null && input.AcceptsNull)
            {
                // A nullable JSON element distinguishes an input without a value from a bound JSON null.
                target.Set(input, input.HoldsJson ? ExplicitJsonNull : null);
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
                // Spec 1232 (#6794): a null for an input that does not accept null takes the type's default under DefaultOnNull,
                // where it has one, and otherwise faults the activity before it runs.
                if (admitted is null)
                {
                    // A member converter may give JSON null a concrete meaning while its CLR property stays non-nullable.
                    if (input.HasConverter && input.Conversion.Read(ExplicitJsonNull, input.Type, report) is { } convertedNull)
                    {
                        target.Set(input, convertedNull);
                        continue;
                    }
                    if (!call.DefaultOnNull || !NullPolicyDefaults.TryGetTypeDefault(input.Type, out var typeDefault))
                        return Fault(Native.NullInputCodes.Refused, $"{Native.NullInputCodes.Refused}: {inputs.Owner}'s input '{key}' does not accept null.");
                    admitted = JsonSerializer.SerializeToNode(typeDefault, input.Type);
                    call.Warn?.Invoke(new Native.NativeWarning(Native.NullInputCodes.Defaulted,
                        $"{inputs.Owner}'s input '{key}' used its type default because DefaultOnNull is enabled.", Information: true));
                }
                // Publishing keeps the authored value, so an enum arrives as the member name the catalog records and Studio
                // offers. The input's own contract reads that, and a conversion or converter the property declares.
                target.Set(input, admitted is null ? null : input.Conversion.Read(JsonSerializer.SerializeToElement(admitted), input.Type, report));
            }
            catch (JsonException error) when (error is IRuntimeFaultClassification { FailureCode: { } code })
            {
                return Fault(code, isProtected ? $"{inputs.Owner}'s protected input '{key}' could not be read." : error.Message);
            }
            catch (JsonConversionException error) when (input.HasConverter)
            {
                return Fault(error.Code, isProtected ? $"{inputs.Owner}'s protected input '{key}' could not be read." : error.Message);
            }
            catch (Exception error) when (error is JsonException or NotSupportedException)
            {
                return Fault("hosted.input-invalid", $"{inputs.Owner}'s input '{key}' cannot be read as {input.Type.Name}: {error.Message}");
            }
        }
        return null;
    }

    // These bound nulls would always be refused by SetInputs. Identify them without creating the activity or
    // running converters so the model can refuse the input before it starts a frame.
    internal static IReadOnlyDictionary<string, string> RequiredNullRefusals(Activities.ActivityRegistration registration, bool defaultOnNull)
    {
        var descriptor = registration.Descriptor;
        if (!descriptor.Inputs.Any(input => input.Required && !input.IsNullable))
            return Native.HostedActivityRef.NoRequiredNullRefusals;
        var inputs = InputsOf(registration);
        return descriptor.Inputs.Where(declared => declared.Required && !declared.IsNullable &&
                inputs.ByKey.GetValueOrDefault(declared.Key) is { AcceptsNull: false, HasConverter: false } input &&
                (!defaultOnNull || !NullPolicyDefaults.TryGetTypeDefault(input.Type, out _)))
            .OrderBy(input => input.Key, StringComparer.Ordinal)
            .ToDictionary(input => input.Key, input => $"{inputs.Owner}'s input '{input.Key}'", StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether the class declares an input that does not accept null, and its type. A member converter may give null a meaning,
    /// so an input that has one is not refused here.
    /// </summary>
    internal static bool RefusesNull(Type activity, string key, [NotNullWhen(true)] out Type? type)
    {
        type = ClassInputs.GetOrAdd(activity, ReadClass).ByKey.GetValueOrDefault(key) is { AcceptsNull: false, HasConverter: false } input ? input.Type : null;
        return type is not null;
    }

    private static Inputs InputsOf(Activities.ActivityRegistration registration) => registration.ImplementationType is { } activity
        ? ClassInputs.GetOrAdd(activity, ReadClass)
        : SourceInputs.GetValue(registration, ReadDescriptor);

    private static Inputs ReadClass(Type activity) => new(activity.Name, Activities.ActivityInputAttribute.InputsOf(activity)
        .Where(input => input.Property.SetMethod is { IsPublic: true })
        .ToDictionary(input => input.Key, input => new Input(input.Key, input.Property.PropertyType, input.Property)
        {
            AcceptsNull = AcceptsNull(input.Property),
            HasConverter = input.Property.IsDefined(typeof(JsonConverterAttribute), inherit: true),
            IsCredential = input.Property.GetCustomAttribute<Activities.ActivityInputAttribute>()?.IsCredential is true,
            IsConnection = Attribute.IsDefined(input.Property, typeof(Activities.ActivityConnectionAttribute), inherit: true)
        }, StringComparer.Ordinal));

    private static Inputs ReadDescriptor(Activities.ActivityRegistration registration) => new(registration.Descriptor.Type, registration.Descriptor.Inputs
        .ToDictionary(input => input.Key, input => new Input(input.Key, registration.FindInputType(input.Key)!, Member: null)
        {
            AcceptsNull = input.IsNullable || Nullable.GetUnderlyingType(registration.FindInputType(input.Key)!) is not null,
            IsCredential = input.IsCredential,
            IsConnection = input.ConnectionType is not null
        }, StringComparer.Ordinal));

    // An input may be null when it is a nullable value type, or a reference type whose setter is not annotated non-null.
    private static bool AcceptsNull(PropertyInfo property) =>
        Nullable.GetUnderlyingType(property.PropertyType) is not null ||
        !property.PropertyType.IsValueType && new NullabilityInfoContext().Create(property).WriteState is not NullabilityState.NotNull;

    /// <summary>The inputs that a run sets, and the name that messages give the activity.</summary>
    private sealed record Inputs(string Owner, IReadOnlyDictionary<string, Input> ByKey);

    private sealed record Input(string Key, Type Type, PropertyInfo? Member)
    {
        public JsonConversionContract Conversion => field ??= JsonConversionContract.For(Type, Member);
        public bool HoldsJson { get; } = Type == typeof(JsonElement) || Type == typeof(JsonElement?);
        public bool AcceptsNull { get; init; }
        public bool HasConverter { get; init; }
        public bool IsCredential { get; init; }
        public bool IsConnection { get; init; }
    }

    /// <summary>Where the values go: the properties of the activity, or the values that a factory receives.</summary>
    private readonly record struct InputTarget(Activities.IActivityImplementation? Activity, Dictionary<string, object?>? Values)
    {
        public void Set(Input input, object? value)
        {
            if (Activity is null) Values![input.Key] = value;
            else input.Member!.SetValue(Activity, value);
        }
    }

    private static Native.Transition Fault(string code, string message) =>
        new(Native.TransitionKind.Fault, Fault: new Native.ActivityFault(code, message));
}
