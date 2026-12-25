using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Primitives.Activation;
using Elsa.Activities.Primitives.Services;
using Elsa.Primitives.Models;
using Elsa.Activities.Runtime.Contracts;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Activities.Primitives;

/// <summary>
/// Primitive activities and their transient CLR activator. A runtime feature with no Design dependency.
/// </summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Runtime")]
[ShellFeature(
    name: "ActivitiesPrimitives",
    DisplayName = "Activities Primitives",
    Description = "Primitive activities and transient CLR activation."
)]
public class ActivitiesPrimitivesFeature : IShellFeature
{
    private static readonly StandaloneTriggerSourceDescriptor EventSource = new("event", 1, "Elsa.Event.Broadcast",
        new ValueTypeDescriptor("Elsa.EventPayload", schemaVersion: 1));

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddActivity<Activities.WriteLine>();
        services.AddActivity<Activities.WriteLines>();
        services.AddActivity<Activities.Log>();
        services.AddActivity<Activities.Fault>();
        services.AddActivity<Activities.Inline>();
        services.AddActivity<Activities.Break>();
        services.AddActivity<Activities.ReadLine>(options => options.UnavailableWhen(static _ =>
            "This host has no interactive console for Read Line. Choose an input or a form instead."));
        services.AddActivity<Activities.PublishEvent>(options => options.UsesKeys(EventTriggerIndex.Namespace));
        services.AddActivity<Activities.Event>(options => options.UsesKeys(EventTriggerIndex.Namespace));

        // The CLR activator binds each activity's scope to the partition of the scope it activates in.
        services.AddPersistenceCore();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IActivityActivationStrategy, ClrActivityActivator>());
        // A distinct type, not the shared generic capability record: TryAddEnumerable de-duplicates by
        // implementation type, so two capabilities of one class silently collapse into whichever composed first.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRuntimeActivityConsumerCapability, ClrActivityConsumerCapability>());

        // Contribute the Event start-trigger's stimulus provider so the publish-time trigger extractor
        // can recognize published Event nodes and index them. Enumerable so other activity features add their own.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IActivityTriggerStimulusProvider, EventTriggerStimulusProvider>());
        services.AddSingleton(new ActivityKeyNamespace(EventTriggerIndex.Namespace,
            AllowsTestDelivery: true, TracksResumption: false));
        services.AddSingleton(new ActivityKeyNamespace(EventTriggerIndex.CorrelationNamespace,
            AllowsTestDelivery: false, TracksResumption: false) { OwnerPrefix = EventTriggerIndex.Namespace });
        services.AddSingleton(new ActivityKeyNamespace(EventTriggerIndex.CorrelatedStartNamespace,
            AllowsTestDelivery: false, TracksResumption: false) { OwnerPrefix = EventTriggerIndex.Namespace });
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITriggerIndex, EventTriggerIndex>());
        services.TryAddEnumerable(ServiceDescriptor.KeyedSingleton<ITriggerIndex, EventTriggerIndex>(
            TriggerReach.Publish));
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITestRunTriggerDriver, EventTestRunDriver>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITestRunWaitDriver, EventTestRunWaitDriver>());

        if (!services.Any(item => item.ServiceType == typeof(WorkflowEventSourceRegistration)))
        {
            if (services.Any(item => item.ServiceType == typeof(StandaloneTriggerSourceDescriptor) && item.IsKeyedService &&
                item.KeyedImplementationInstance is StandaloneTriggerSourceDescriptor descriptor && descriptor.SourceFamily == EventSource.SourceFamily))
                throw new InvalidOperationException("The canonical workflow Event producer ID is already owned by another source.");
            services.AddSingleton(new WorkflowEventSourceRegistration());
            // Reserve the stable producer identity only. No external producer context or ingress port is installed.
            services.AddKeyedSingleton<StandaloneTriggerSourceDescriptor>(typeof(WorkflowEventSourceRegistration), EventSource);
            services.AddScoped(_ => new StandaloneTriggerSourceCapability(EventSource, true)
                { WorkflowIntentKind = PublishStimulusConstants.PublishStimulusIntentKind });
        }
    }

    private sealed class WorkflowEventSourceRegistration;
}
