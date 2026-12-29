using CShells.Features;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Options;
using Elsa.Workflows.Engine.Serving.ActivationStrategies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Engine.Serving;

/// <summary>
/// Serves a shell's publications on the engine (definitions on the engine, owner decision 1). After every
/// other feature has registered, it registers the engine's activation coordinator, which the publication package
/// leaves to its host, and puts the engine's trigger extractor in the place of that package's default. A shell that
/// registers another implementation of either is refused when it is built, with the implementation named, since one
/// implementation serves per shell (constitution 2.6.2). Trigger index observers remain registered for the
/// activation coordinator, including Studio's workflow library observer.
/// </summary>
/// <remarks>
/// The feature serves on the engine that <c>WorkflowsEngineHosting</c> or <c>WorkflowsRuntimeHosting</c> composes. A shell
/// without one is refused when it is built. The activity registry applies the module's availability decision to the
/// version the workflow pins.
/// </remarks>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Workflows")]
[ManifestFeatureCategory("Runtime")]
[ShellFeature(
    name: FeatureName,
    DisplayName = "Workflow Engine",
    Description = "Serves this shell's publications on the engine: uses the engine's activation coordinator and trigger extractor. Requires a host that composes the engine's serving state.",
    DependsOn = new object[] { "WorkflowsPublishing" })]
public class WorkflowsEngineFeature : IShellFeature, IPostConfigureShellServices
{
    public const string FeatureName = "WorkflowsEngine";

    /// <summary>The publication package's trigger extractor, the default this feature replaces; named so that this project needs no reference to its module.</summary>
    internal const string DefaultExtractorTypeName = "Elsa.Workflows.Runtime.Services.Triggers.WorkflowTriggerBindingExtractor";

    /// <summary>The persistence mode of every workflow that does not choose its own.</summary>
    [ManifestSetting(DisplayName = "Default persistence mode",
        Description = "When a workflow that does not choose its own mode saves its state: Durable, Balanced or Ephemeral.",
        Category = "Persistence", DefaultValue = "Balanced")]
    public PersistenceMode DefaultPersistenceMode { get; set; } = PersistenceMode.Balanced;

    public virtual void ConfigureServices(IServiceCollection services)
    {
        services.TryAddSingleton<IRuntimePersistenceModeResolver>(new EnginePersistenceModeResolver(DefaultPersistenceMode));
        services.TryAddEnumerable(
        [
            ServiceDescriptor.Singleton<IWorkflowActivationStrategy, SingletonStrategy>(),
            ServiceDescriptor.Singleton<IWorkflowActivationStrategy, CorrelatedSingletonStrategy>(),
            ServiceDescriptor.Singleton<IWorkflowActivationStrategy, CorrelationStrategy>()
        ]);
        services.TryAddSingleton<WorkflowActivationStrategies>();
        services.Replace(ServiceDescriptor.Scoped<Elsa.Activities.IActivityRegistry, EngineActivityRegistry>());
        services.TryAddScoped(provider => (provider.GetService<EngineServing>()?.Capabilities ?? EngineHostCapabilities.All).ForActivities);
    }

    public virtual void PostConfigureServices(IServiceCollection services)
    {
        RequireEngineHost(services);

        ReplaceDefaultExtractor(services);
        // A singleton, as the default it replaces is: it is stateless, so a consumer of any lifetime resolves it.
        services.AddSingleton<IWorkflowTriggerBindingExtractor, EngineTriggerBindingExtractor>();

        if (services.FirstOrDefault(descriptor => descriptor.ServiceType == typeof(IWorkflowActivationCoordinator) && !descriptor.IsKeyedService) is { } other)
            throw Refusal<IWorkflowActivationCoordinator>(other, "registers the engine's");
        services.AddScoped<IWorkflowActivationCoordinator>(provider => new EngineActivationCoordinator(
            provider.GetRequiredService<IWorkflowActivationAuthority>(),
            provider.GetRequiredService<IWorkflowActivationSwitch>(),
            provider.GetRequiredService<IWorkflowExecutableSourceReferenceStore>(),
            provider.GetRequiredService<IWorkflowExecutableRootWriteLeaseManager>(),
            provider.GetRequiredService<IWorkflowExecutableStore>(),
            provider.GetRequiredService<IWorkflowTriggerBindingStore>(),
            provider.GetRequiredService<EngineServing>(),
            provider.GetService<TimeProvider>() ?? TimeProvider.System,
            provider.GetService<IRecurringTriggerScheduleStore>(),
            provider.GetService<IOptions<ActivationChannelOptions>>()?.Value,
            provider.GetServices<IWorkflowTriggerIndexObserver>(),
            provider.GetService<ILogger<EngineActivationCoordinator>>(),
            provider.GetService<IPersistenceAccessContextAccessor>())
        {
            ActivityRegistry = provider.GetService<Elsa.Activities.IActivityRegistry>(),
            EventPublications = provider.GetService<IEngineEventPublicationRegistration>(),
            TriggerIndexes = provider.GetServices<Elsa.Activities.ITriggerIndex>().ToArray(),
            PersistenceModes = provider.GetRequiredService<IRuntimePersistenceModeResolver>(),
            ActivationStrategies = provider.GetRequiredService<WorkflowActivationStrategies>()
        });
    }

    /// <summary>
    /// Removes the publication package's default extractor; refuses the shell when it registers anything else for it,
    /// which this feature would otherwise replace without a word.
    /// </summary>
    private static void ReplaceDefaultExtractor(IServiceCollection services)
    {
        foreach (var descriptor in services.Where(descriptor => descriptor.ServiceType == typeof(IWorkflowTriggerBindingExtractor) && !descriptor.IsKeyedService).ToArray())
        {
            if (descriptor.ImplementationType?.FullName != DefaultExtractorTypeName)
                throw Refusal<IWorkflowTriggerBindingExtractor>(descriptor, $"replaces the default ({DefaultExtractorTypeName}) with the engine's");
            services.Remove(descriptor);
        }
    }

    private static InvalidOperationException Refusal<TContract>(ServiceDescriptor other, string whatTheFeatureDoes) => new(
        $"The {FeatureName} feature {whatTheFeatureDoes} {typeof(TContract).Name}, and this shell registers {Describe(other)} for it. " +
        $"One implementation serves per shell: remove that registration, or leave the {FeatureName} feature out of the shell.");

    private static string Describe(ServiceDescriptor descriptor) =>
        descriptor.ImplementationType?.FullName ?? descriptor.ImplementationInstance?.GetType().FullName ??
        $"a factory ({descriptor.ImplementationFactory?.Method.DeclaringType?.FullName ?? "unknown"})";

    private static void RequireEngineHost(IServiceCollection services)
    {
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(EngineServing) && !descriptor.IsKeyedService))
            throw new InvalidOperationException(
                $"The {FeatureName} feature serves on the engine the host composes, and this host composes none. " +
                "Select WorkflowsEngineHosting for an in-process shell, or WorkflowsRuntimeHosting for a web shell.");
    }
}
