using Elsa.Workflows.Engine.Serving;
using Microsoft.Extensions.DependencyInjection;
using Activities = Elsa.Activities;

namespace Elsa.Workflows.Engine.Hosting.TestSupport;

public static partial class Compiled
{
    /// <summary>Installs the activity modules that every host has. A test that uses HTTP installs that module itself.</summary>
    public static void InstallActivities(IServiceCollection services)
    {
        new Elsa.Activities.Primitives.ActivitiesPrimitivesFeature().ConfigureServices(services);
        new Elsa.Activities.ControlFlow.ActivitiesControlFlowFeature().ConfigureServices(services);
        new Elsa.Activities.Sequence.ActivitiesSequenceFeature().ConfigureServices(services);
        new Elsa.Activities.Graph.Runtime.GraphActivitiesRuntimeHostingFeature().ConfigureServices(services);
        new Elsa.Activities.Flowchart.ActivitiesFlowchartFeature().ConfigureServices(services);
        new Elsa.Workflows.Runtime.Scheduling.WorkflowsRuntimeScheduleCalculationFeature().ConfigureServices(services);
        new Elsa.Activities.Scheduling.KernelActivitiesSchedulingFeature().ConfigureServices(services);
        new Elsa.Activities.Scripting.ActivitiesScriptingFeature().ConfigureServices(services);
        new Elsa.Activities.DispatchWorkflow.Design.DispatchWorkflowDesignFeature().ConfigureServices(services);
    }

    /// <summary>The registration that <c>AddActivity</c> makes for a class.</summary>
    public static Activities.ActivityRegistration RegistrationOf<TActivity>() where TActivity : class, Activities.IActivityImplementation
    {
        var services = new ServiceCollection();
        Activities.ActivityServiceCollectionExtensions.AddActivity<TActivity>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<Activities.ActivityRegistration>();
    }

    public static Activities.IActivityRegistry FixtureActivityRegistry(KernelHostCapabilities capabilities,
        IEnumerable<Activities.IActivitySource>? sources = null, IEnumerable<Activities.ActivityRegistration>? additional = null)
    {
        var services = InstalledServices(capabilities);
        var extra = (additional ?? []).ToArray();
        var replaced = extra.Select(registration => registration.Descriptor.Type).ToHashSet(StringComparer.Ordinal);
        return new KernelActivityRegistry(services.GetServices<Activities.ActivityRegistration>()
            .Where(registration => !replaced.Contains(registration.Descriptor.Type)).Concat(extra), sources ?? [], services);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<KernelHostCapabilities, IServiceProvider> Installed = new();

    /// <summary>The activities a host installs, for tests that map and run workflows without a shell.</summary>
    public static IServiceProvider InstalledServices(KernelHostCapabilities? capabilities = null) =>
        Installed.GetOrAdd(capabilities ?? KernelHostCapabilities.All, static capabilities =>
        {
            var services = new ServiceCollection().AddLogging();
            services.AddSingleton(new Activities.ActivityRuntimeCapabilities { Schedules = capabilities.Schedules, Timers = capabilities.Timers,
                Children = capabilities.Children, RequestEndpoints = capabilities.RequestEndpoints });
            services.AddSingleton(new Elsa.Workflows.Runtime.Core.StandaloneTriggers.RuntimeTriggerCapabilities(storedPublishStarts: true));
            InstallActivities(services);
            new Elsa.Activities.Http.KernelActivitiesHttpFeature().ConfigureServices(services);
            return services.BuildServiceProvider().CreateScope().ServiceProvider;
        });

    /// <summary>What a host serves, with the start triggers of the shipped HTTP and scheduling modules.</summary>
    public static KernelServing InstalledServing(KernelHostCapabilities? capabilities = null, bool protectsRequestStarts = false)
    {
        capabilities ??= KernelHostCapabilities.All;
        var services = new ServiceCollection();
        services.AddSingleton(new Elsa.Workflows.Runtime.Core.StandaloneTriggers.RuntimeTriggerCapabilities(storedPublishStarts: true)
            { ServedRequestStarts = true, ServedRequestWaits = capabilities.RequestWaits });
        services.AddSingleton<Elsa.Workflows.Runtime.Scheduling.IRecurringScheduleCalculator, Elsa.Workflows.Runtime.Scheduling.RecurringScheduleCalculator>();
        new Elsa.Activities.Scheduling.KernelActivitiesSchedulingFeature().ConfigureServices(services);
        new Elsa.Activities.Http.KernelActivitiesHttpFeature().ConfigureServices(services);
        var modules = services.BuildServiceProvider();
        return new(capabilities, null, [.. modules.GetKeyedServices<Activities.ITriggerIndex>(Activities.TriggerReach.Request)],
            [.. modules.GetKeyedServices<Activities.ITriggerIndex>(Activities.TriggerReach.Recurrence)]) { ProtectsRequestStarts = protectsRequestStarts };
    }

    /// <summary>Serves <paramref name="workflow"/> in the slot of its id, without the stored publication that a host starts from.</summary>
    public static void Serve(this KernelServing serving, Elsa.Workflows.Engine.Model.Workflow workflow) =>
        serving.Apply(serving.Plan(workflow.Id, new(workflow.Id, workflow.Definition, KernelServing.DefaultSlotName, Guid.NewGuid().ToString("N"), workflow, 1)));

    /// <summary>The slot and endpoint that a request to this route starts, or null when none does.</summary>
    public static (KernelServedSlot Slot, string Node)? HttpStart(this KernelServing serving, string method, string path) =>
        serving.Slots.SelectMany(slot => (slot.RequestStarts ?? new Dictionary<string, Activities.TriggerStart>())
                .Where(start => start.Value.Key == $"http:{method}:{path}").Select(start => ((KernelServedSlot, string)?)(slot, start.Key)))
            .SingleOrDefault();
}
