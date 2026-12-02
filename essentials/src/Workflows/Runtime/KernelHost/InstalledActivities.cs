using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Runtime.Core.Serialization;
using Elsa.Serialization.Core;
using Microsoft.Extensions.DependencyInjection;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>
/// The .NET activities a host or module installs, run on the kernel: each registered <see cref="IActivity"/> that runs
/// once and finishes, such as an <c>Activity&lt;TResult&gt;</c>. Publishing refuses one this host does not run
/// (<see cref="Refusal"/>). A run creates the activity from the scope's services, sets its inputs by their keys, runs it
/// and answers with its result as JSON, written with the activity value profile so that its contract's result paths
/// read it, as they did before the kernel. A shell that registers no types installs none.
/// </summary>
internal sealed class InstalledActivities(IWellKnownTypeRegistry? types)
{
    private static readonly JsonSerializerOptions ValueJson = ActivityValueJsonProfile.CreateOptions();
    private static readonly ConcurrentDictionary<Type, IReadOnlyDictionary<string, PropertyInfo>> InputProperties = new();

    /// <summary>Why this host does not run the installed activity registered under <paramref name="activity"/>, or null.</summary>
    public string? Refusal(string activity)
    {
        if (types is null || !types.TryGetTypeOrDefault(activity, out var type) || !typeof(IActivity).IsAssignableFrom(type) || type.IsAbstract)
            return $"{activity} is an activity this host does not know. Remove the node, or replace it with an activity this host runs.";
        if (typeof(IStatefulActivity).IsAssignableFrom(type))
            return $"{type.Name} waits before it finishes, and this host does not run installed activities that wait yet. " +
                "Remove the node, or replace it with an activity that finishes when it runs.";
        return null;
    }

    /// <summary>Runs one activation of an installed activity with services from <paramref name="services"/>.</summary>
    public async ValueTask<Native.Transition> RunAsync(IServiceProvider services, Native.NativeHostedCall call, CancellationToken cancellationToken)
    {
        if (Refusal(call.Activity) is { } refused) return Fault("hosted.unavailable", refused);
        types!.TryGetTypeOrDefault(call.Activity, out var type);
        var activity = (IActivity)ActivatorUtilities.CreateInstance(services, type);
        try
        {
            if (Hydrate(activity, type, call.Inputs) is { } invalid) return invalid;
            var context = new ActivityExecutionContext(call.Instance, call.Frame, call.Attempt.ToString(CultureInfo.InvariantCulture), call.Node,
                cancellationToken, triggerPayload: null, triggerNodeId: null, operationKey: call.EffectKey, targetOperationKey: null);
            return await activity.ExecuteAsync(context) switch
            {
                IActivityCompletionTransition done => new Native.Transition(Native.TransitionKind.Complete, Result(done), done.Outcome),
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

    private static JsonNode? Result(IActivityCompletionTransition done) =>
        done.Result is null or ActivityUnit ? null : JsonSerializer.SerializeToNode(done.Result, done.ResultType, ValueJson);

    private static Native.Transition? Hydrate(IActivity activity, Type type, JsonObject inputs)
    {
        var properties = InputProperties.GetOrAdd(type, Discover);
        foreach (var (key, value) in inputs)
        {
            if (!properties.TryGetValue(key, out var property))
                return Fault("hosted.input-unknown", $"{type.Name} has no input '{key}'. Republish the workflow against the installed activity.");
            if (value is null && property.PropertyType.IsValueType && Nullable.GetUnderlyingType(property.PropertyType) is null)
                return Fault("hosted.input-invalid", $"{type.Name}'s input '{key}' takes a {property.PropertyType.Name}, and its value is null.");
            try
            {
                property.SetValue(activity, value?.Deserialize(property.PropertyType, ValueJson));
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
            inputs.TryAdd(attribute.Key ?? property.Name, property);
        }
        return inputs;
    }

    private static ActivityInputAttribute? FindAttribute(PropertyInfo property)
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
