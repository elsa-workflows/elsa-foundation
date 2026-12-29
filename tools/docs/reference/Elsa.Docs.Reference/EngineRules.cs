using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CShells.Features;
using Elsa.Activities;
using Elsa.Integrations.Connectors.Microsoft365;
using Elsa.Integrations.Connectors.Slack;
using Elsa.Primitives.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Docs.Reference;

/// <summary>
/// Reads the activities from their registrations. A feature installs an activity with <c>AddActivity&lt;T&gt;()</c>, and
/// Studio, publication and the workflow engine all read the descriptor that call derives from the class. The generator
/// runs the same feature code, so it reads what a host with these features offers and refuses.
/// </summary>
internal static class EngineRules
{
    /// <summary>The features and connectors that install activities. <see cref="Load"/> fails when a declared activity is in none of them.</summary>
    private static readonly IShellFeature[] Features =
    [
        new Elsa.Activities.Compensation.ActivitiesCompensationFeature(),
        new Elsa.Activities.ControlFlow.ActivitiesControlFlowFeature(),
        new Elsa.Activities.DispatchWorkflow.Design.DispatchWorkflowDesignFeature(),
        new Elsa.Activities.Flowchart.ActivitiesFlowchartFeature(),
        new Elsa.Activities.Graph.Runtime.GraphActivitiesRuntimeHostingFeature(),
        new Elsa.Activities.Primitives.ActivitiesPrimitivesFeature(),
        new Elsa.Activities.Scheduling.ActivitiesSchedulingFeature(),
        new Elsa.Activities.Scripting.ActivitiesScriptingFeature(),
        new Elsa.Activities.Sequence.ActivitiesSequenceFeature(),
        new Elsa.Activities.Bpmn.ActivitiesBpmnFeature(),
        new Elsa.Activities.Http.ActivitiesHttpFeature(),
        new Elsa.Decisions.Workflows.DecisionsWorkflowsFeature(),
        new Elsa.UserTasks.UserTasksRuntimeFeature(),
    ];

    public static IReadOnlyList<ActivityRegistration> Load()
    {
        // Each feature gets its own collection: only the activity registrations are read, and no other service is created.
        var registrations = Features.SelectMany(feature => Registrations(feature.ConfigureServices))
            .Concat(Registrations(services => services.AddMicrosoft365Connector()))
            .Concat(Registrations(services => services.AddSlackConnector()))
            .ToArray();

        var registered = registrations.Select(registration => registration.ImplementationType).OfType<Type>().ToHashSet();
        var missing = DeclaredActivities().Where(type => !registered.Contains(type)).Select(type => type.FullName!).Order(StringComparer.Ordinal).ToArray();
        if (missing.Length > 0)
            throw new GeneratorException(
                "These activity classes are in none of the features that the reference generator reads, so they would be left out of the reference: " +
                string.Join(", ", missing) + ". Add the feature that registers each to EngineRules.Features.");
        return registrations;
    }

    private static ActivityRegistration[] Registrations(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        configure(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        return scope.ServiceProvider.GetServices<ActivityRegistration>().ToArray();
    }

    private static IEnumerable<Type> DeclaredActivities() =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, "Elsa.*.dll")
            .Select(Assembly.LoadFrom)
            .SelectMany(LoadableTypes)
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsDefined(typeof(ActivityAttribute), inherit: false));

    private static Type[] LoadableTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException error) { return error.Types.OfType<Type>().ToArray(); }
    }

    public static string Runs(ActivityDescriptor descriptor) => descriptor switch
    {
        { Background: not null } => "As a background job. Meanwhile, the run can still receive a cancel or a timer",
        { WaitsOnTimerOnly: true } => "Waits for a timer of the run",
        { Kind: ActivityKind.Waiting } => "Waits until what it waits for arrives",
        { Kind: ActivityKind.Composite } => "Runs its child activities",
        _ => "Within the workflow's turn",
    };

    /// <summary>
    /// The value that the class gives each input, by input key: the engine sets only the bound inputs, so an unbound input
    /// keeps it. Null when the class gives none, which does not say that the activity applies no default in its own code.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> Defaults(ActivityRegistration registration)
    {
        var type = registration.ImplementationType ?? throw new GeneratorException($"The registration of '{registration.Descriptor.Type}' names no class.");
        var instance = Create(type);
        return registration.Descriptor.Inputs.ToDictionary(input => input.Key,
            input => registration.FindInputMember(input.Key) is { } property ? Text(property.GetValue(instance)) : null, StringComparer.Ordinal);
    }

    private static object Create(Type type)
    {
        try
        {
            var constructor = type.GetConstructors().OrderBy(candidate => candidate.GetParameters().Length).First();
            var arguments = constructor.GetParameters().Select(parameter => parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null).ToArray();
            // A constructor runs the property initializers before its own body. A body that refuses a missing service
            // (here: null) has by then set every start value, so the instance is kept when only the body throws.
            var instance = RuntimeHelpers.GetUninitializedObject(type);
            try { constructor.Invoke(instance, arguments); }
            catch (TargetInvocationException error) when (error.InnerException is ArgumentException) { }
            return instance;
        }
        catch (Exception error) when (error is TargetInvocationException or MemberAccessException or InvalidOperationException)
        {
            throw new GeneratorException($"Could not create {type.FullName} to read the values its inputs start with: {error.InnerException?.Message ?? error.Message}");
        }
    }

    private static string? Text(object? value) => value switch
    {
        null => null,
        string { Length: 0 } => null,
        string text => text,
        bool flag => flag ? "true" : "false",
        Enum member => member.ToString(),
        TimeSpan span => span.ToString("c"),
        System.Collections.ICollection { Count: 0 } => null,
        JsonElement element => element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null || element.GetRawText() is "{}" or "[]" ? null : element.GetRawText(),
        _ => JsonSerializer.Serialize(value),
    };

    /// <summary>The longest time limit the engine accepts on the timeout input of a background activity.</summary>
    public static TimeSpan MaxTimeout => BoundedTimeout.OneDay;

    internal static string Duration(long milliseconds)
    {
        var span = TimeSpan.FromMilliseconds(milliseconds);
        return span.TotalDays >= 1 && span.TotalDays % 1 == 0 ? Plural((long)span.TotalDays, "day")
            : span.TotalHours >= 1 && span.TotalHours % 1 == 0 ? Plural((long)span.TotalHours, "hour")
            : span.TotalSeconds >= 1 && span.TotalSeconds % 1 == 0 ? Plural((long)span.TotalSeconds, "second")
            : Plural(milliseconds, "millisecond");

        static string Plural(long count, string unit) => count == 1 ? $"1 {unit}" : $"{count:N0} {unit}s";
    }
}
