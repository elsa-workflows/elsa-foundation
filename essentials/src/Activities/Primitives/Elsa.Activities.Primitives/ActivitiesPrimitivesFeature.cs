extern alias ActivityContracts;

using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Primitives.Activation;
using Elsa.Activities.Primitives.Services;
using Elsa.Activities.Runtime.Contracts;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Registered = ActivityContracts::Elsa.Activities;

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
    private static readonly RuntimeHistorySourceSupport PublicationHistory = RuntimeHistorySourceSupport.ForSourceOwner(
        PublishStimulusConstants.PublishStimulusIntentKind, [RuntimeHistorySourceFactKind.StimulusPublicationCommitted]);

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Activities.Event))
        {
            KeyPrefix = EventTriggerIndex.Namespace,
            PersistedFrameType = "Kernel.Native.Event",
            ReadsVersionZeroWaitState = true
        });
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Activities.PublishEvent))
        {
            KeyPrefix = EventTriggerIndex.Namespace
        });
        RegisterConsoleActivity<Activities.WriteLine, string>(services, Activities.WriteLine.TypeKey, "text", nameof(Activities.WriteLine.Text),
            required: true, effectFree: true, outcomes: ["Done"]);
        RegisterConsoleActivity<Activities.WriteLines, List<string>>(services, Activities.WriteLines.TypeKey, nameof(Activities.WriteLines.Lines),
            nameof(Activities.WriteLines.Lines), required: false, effectFree: false, outcomes: []);
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Activities.Log)));
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Activities.Fault)));
        services.AddScoped(static _ => Activities.Inline.Register());
        services.AddScoped(static _ => Activities.Break.Register());
        Registered.ActivityServiceCollectionExtensions.AddActivityRegistry(services);
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Activities.ReadLine),
            _ => "This host has no interactive console for Read Line. Choose an input or a form instead."));

        // The CLR activator binds each activity's scope to the partition of the scope it activates in.
        services.AddPersistenceCore();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IActivityActivationStrategy, ClrActivityActivator>());
        // A distinct type, not the shared generic capability record: TryAddEnumerable de-duplicates by
        // implementation type, so two capabilities of one class silently collapse into whichever composed first.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRuntimeActivityConsumerCapability, ClrActivityConsumerCapability>());

        // Contribute the Event start-trigger's stimulus provider so the publish-time trigger extractor
        // can recognize published Event nodes and index them. Enumerable so other activity features add their own.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IActivityTriggerStimulusProvider, EventTriggerStimulusProvider>());
        services.AddSingleton(new ActivityContracts::Elsa.Activities.ActivityKeyNamespace(EventTriggerIndex.Namespace,
            AllowsTestDelivery: true, TracksResumption: false) { AllowsLegacyTestDelivery = true });
        services.AddSingleton(new ActivityContracts::Elsa.Activities.ActivityKeyNamespace(EventTriggerIndex.CorrelationNamespace,
            AllowsTestDelivery: false, TracksResumption: false) { OwnerPrefix = EventTriggerIndex.Namespace });
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ActivityContracts::Elsa.Activities.ITriggerIndex, EventTriggerIndex>());
        services.TryAddEnumerable(ServiceDescriptor.KeyedSingleton<ActivityContracts::Elsa.Activities.ITriggerIndex, EventTriggerIndex>(
            ActivityContracts::Elsa.Activities.TriggerReach.Publish));
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITestRunTriggerDriver, EventTestRunDriver>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITestRunWaitDriver, EventTestRunWaitDriver>());

        // Preserve the named Event wire and producer identity. Actor Hosting owns live delivery.
        services.TryAddSingleton<PublishStimulusStagingBuffer>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStimulusDeliveryIntentAdapter, PublishStimulusIntentAdapter>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IRuntimeCheckpointCommitEnricher, PublishStimulusSchemaGuard>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IRuntimeCheckpointCommitEnricher, PublishStimulusHistoryEnricher>());
        if (!services.Any(descriptor => ReferenceEquals(descriptor.ImplementationInstance, PublicationHistory)))
            services.AddSingleton(PublicationHistory);
        services.TryAddSingleton<IPublishStimulusStager>(
            serviceProvider => serviceProvider.GetRequiredService<PublishStimulusStagingBuffer>());
        services.TryAddSingleton<IPublishStimulusStagingAccessor>(
            serviceProvider => serviceProvider.GetRequiredService<PublishStimulusStagingBuffer>());
        if (!services.Any(item => item.ServiceType == typeof(WorkflowEventSourceRegistration)))
        {
            if (services.Any(item => item.ServiceType == typeof(StandaloneTriggerSourceDescriptor) && item.IsKeyedService &&
                item.KeyedImplementationInstance is StandaloneTriggerSourceDescriptor descriptor && descriptor.SourceFamily == PublishStimulusIntentAdapter.SourceDescriptor.SourceFamily))
                throw new InvalidOperationException("The canonical workflow Event producer ID is already owned by another source.");
            services.AddSingleton(new WorkflowEventSourceRegistration());
            // Reserve the stable producer identity only. No external producer context or ingress port is installed.
            services.AddKeyedSingleton<StandaloneTriggerSourceDescriptor>(typeof(WorkflowEventSourceRegistration), PublishStimulusIntentAdapter.SourceDescriptor);
            services.AddScoped(_ => new StandaloneTriggerSourceCapability(PublishStimulusIntentAdapter.SourceDescriptor, true)
                { WorkflowIntentKind = PublishStimulusConstants.PublishStimulusIntentKind });
        }
    }

    private static void RegisterConsoleActivity<TActivity, TInput>(IServiceCollection services, string key,
        string inputKey, string displayName, bool required, bool effectFree, string[] outcomes)
        where TActivity : class, Registered.IActivity
    {
        var implementation = typeof(TActivity);
        var input = TypeReferenceFactory.FromClrType(typeof(TInput), TypeAliasConvention.CanonicalAlias);
        var unit = TypeReferenceFactory.FromClrType(typeof(ActivityUnit), TypeAliasConvention.CanonicalAlias);
        var descriptor = new Registered.ActivityDescriptor(key, ActivityTypeMetadata.GetRegisteredVersion(implementation),
            Registered.ActivityKind.Leaf,
            [new Registered.ActivityInputDescriptor(inputKey, input.Alias, required)
            {
                CollectionKind = input.CollectionKind.ToString(), DisplayName = displayName, IsNullable = true,
                SecretBindingRefusal = Registered.SecretBindingRefusalReason.EchoedToOutput
            }],
            [], outcomes, [], Structure: null, IsTrigger: false, Registered.SideEffectProfile.ReplaySafe, effectFree,
            WaitsOnTimerOnly: false, Background: null, new Registered.ActivityPresentation(implementation.Name, Icon: "Terminal"))
        {
            Result = new Registered.ActivityResultDescriptor(unit.Alias, unit.CollectionKind.ToString())
        };
        var create = ActivatorUtilities.CreateFactory<TActivity>(Type.EmptyTypes);
        services.AddScoped(_ => new Registered.ActivityRegistration(implementation, descriptor, scope => create(scope, null)));
    }

    private sealed class WorkflowEventSourceRegistration;
}
