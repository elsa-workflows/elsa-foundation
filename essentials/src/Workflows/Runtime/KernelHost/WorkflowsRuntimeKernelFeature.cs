using CShells.Features;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Options;
using Elsa.Workflows.Runtime.KernelHost.ActivationStrategies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>
/// Serves a shell's publications on the clean-slate kernel (definitions on the kernel, owner decision 1). After every
/// other feature has registered, it puts the kernel's implementations of two replacement contracts in the place of the old
/// core's defaults: <see cref="KernelActivationCoordinator"/> for the activation coordinator and
/// <see cref="KernelTriggerBindingExtractor"/> for the trigger extractor. It replaces only those defaults; a shell that
/// registers another implementation of either is refused when it is built, with the implementation named, since one
/// implementation serves per shell (constitution 2.6.2). Trigger index observers remain registered for the
/// activation coordinator, including Studio's workflow library observer.
/// </summary>
/// <remarks>
/// The host composes what the kernel shares across shells and registers each by instance, so every shell resolves the
/// host's own: <see cref="KernelServing"/> and <see cref="IScheduleActors"/>. A shell without them is refused when it is
/// built. The activity registry applies the module's availability decision to the version the workflow pins.
/// </remarks>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Workflows")]
[ManifestFeatureCategory("Runtime")]
[ShellFeature(
    name: FeatureName,
    DisplayName = "Workflows Runtime Kernel",
    Description = "Serves this shell's publications on the clean-slate kernel: uses the kernel's activation coordinator and trigger extractor. Requires a host that composes the kernel's serving state.",
    DependsOn = new object[] { "WorkflowsPublishing" })]
public class WorkflowsRuntimeKernelFeature : IShellFeature, IPostConfigureShellServices
{
    public const string FeatureName = "WorkflowsRuntimeKernel";

    /// <summary>The old core's activation coordinator, the default this feature replaces; named so that this project needs no reference to its module.</summary>
    public const string DefaultCoordinatorTypeName = "Elsa.Workflows.Runtime.Services.Executables.WorkflowActivationCoordinator";

    /// <summary>The old core's trigger extractor, the default this feature replaces.</summary>
    public const string DefaultExtractorTypeName = "Elsa.Workflows.Runtime.Services.Triggers.WorkflowTriggerBindingExtractor";

    /// <summary>The persistence mode of every workflow that does not choose its own.</summary>
    [ManifestSetting(DisplayName = "Default persistence mode",
        Description = "When a workflow that does not choose its own mode saves its state: Durable, Balanced or Ephemeral.",
        Category = "Persistence", DefaultValue = "Balanced")]
    public PersistenceMode DefaultPersistenceMode { get; set; } = PersistenceMode.Balanced;

    public virtual void ConfigureServices(IServiceCollection services)
    {
        services.TryAddSingleton<IRuntimePersistenceModeResolver>(new KernelPersistenceModeResolver(DefaultPersistenceMode));
        services.TryAddEnumerable(
        [
            ServiceDescriptor.Singleton<IWorkflowActivationStrategy, SingletonStrategy>(),
            ServiceDescriptor.Singleton<IWorkflowActivationStrategy, CorrelatedSingletonStrategy>(),
            ServiceDescriptor.Singleton<IWorkflowActivationStrategy, CorrelationStrategy>()
        ]);
        services.TryAddSingleton<WorkflowActivationStrategies>();
        services.Replace(ServiceDescriptor.Scoped<Elsa.Activities.IActivityRegistry, KernelActivityRegistry>());
        services.TryAddScoped(provider => (provider.GetService<KernelServing>()?.Capabilities ?? KernelHostCapabilities.All).ForActivities);
    }

    public virtual void PostConfigureServices(IServiceCollection services)
    {
        RequireShared<KernelServing>(services);
        RequireShared<IScheduleActors>(services);

        ReplaceDefault<IWorkflowTriggerBindingExtractor>(services, DefaultExtractorTypeName);
        // A singleton, as the default it replaces is: it is stateless, so a consumer of any lifetime resolves it.
        services.AddSingleton<IWorkflowTriggerBindingExtractor, KernelTriggerBindingExtractor>();

        ReplaceDefault<IWorkflowActivationCoordinator>(services, DefaultCoordinatorTypeName);
        services.AddScoped<IWorkflowActivationCoordinator>(provider => new KernelActivationCoordinator(
            provider.GetRequiredService<IWorkflowActivationAuthority>(),
            provider.GetRequiredService<IWorkflowActivationSwitch>(),
            provider.GetRequiredService<IWorkflowExecutableSourceReferenceStore>(),
            provider.GetRequiredService<IWorkflowExecutableRootWriteLeaseManager>(),
            provider.GetRequiredService<IWorkflowExecutableStore>(),
            provider.GetRequiredService<IWorkflowTriggerBindingStore>(),
            provider.GetRequiredService<KernelServing>(),
            provider.GetRequiredService<IScheduleActors>(),
            provider.GetService<TimeProvider>() ?? TimeProvider.System,
            provider.GetService<IRecurringTriggerScheduleStore>(),
            provider.GetService<IOptions<ActivationChannelOptions>>()?.Value,
            provider.GetServices<IWorkflowTriggerIndexObserver>(),
            provider.GetService<ILogger<KernelActivationCoordinator>>(),
            provider.GetService<IPersistenceAccessContextAccessor>())
        {
            ActivityRegistry = provider.GetService<Elsa.Activities.IActivityRegistry>(),
            EventPublications = provider.GetService<IKernelEventPublicationRegistration>(),
            TriggerIndexes = provider.GetServices<Elsa.Activities.ITriggerIndex>().ToArray(),
            PersistenceModes = provider.GetRequiredService<IRuntimePersistenceModeResolver>(),
            ActivationStrategies = provider.GetRequiredService<WorkflowActivationStrategies>()
        });
    }

    /// <summary>Whether the shell whose services these are composes this feature: its trigger extractor is the kernel's.</summary>
    public static bool IsComposedIn(IServiceProvider shellServices) =>
        shellServices.GetService<IWorkflowTriggerBindingExtractor>() is KernelTriggerBindingExtractor;

    /// <summary>
    /// Removes the old core's default of <typeparamref name="TContract"/>; refuses the shell when it registers anything else
    /// for it, which this feature would otherwise replace without a word.
    /// </summary>
    private static void ReplaceDefault<TContract>(IServiceCollection services, string defaultTypeName)
    {
        foreach (var descriptor in services.Where(descriptor => descriptor.ServiceType == typeof(TContract) && !descriptor.IsKeyedService).ToArray())
        {
            if (descriptor.ImplementationType?.FullName == defaultTypeName)
            {
                services.Remove(descriptor);
                continue;
            }
            throw new InvalidOperationException(
                $"The {FeatureName} feature replaces the shell's {typeof(TContract).Name} with the kernel's, and this shell registers " +
                $"{Describe(descriptor)} for it, which is not the default it replaces ({defaultTypeName}). One implementation serves per shell: " +
                $"remove that registration, or leave the {FeatureName} feature out of the shell.");
        }
    }

    private static string Describe(ServiceDescriptor descriptor) =>
        descriptor.ImplementationType?.FullName ?? descriptor.ImplementationInstance?.GetType().FullName ??
        $"a factory ({descriptor.ImplementationFactory?.Method.DeclaringType?.FullName ?? "unknown"})";

    private static void RequireShared<TService>(IServiceCollection services)
    {
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(TService) && !descriptor.IsKeyedService))
            throw new InvalidOperationException(
                $"The {FeatureName} feature serves on the kernel the host composes, and this host composes no {typeof(TService).Name}. " +
                "Select WorkflowsRuntimeKernelInProcessHosting for an in-process shell, " +
                "WorkflowsRuntimeKernelHosting for a web shell, or configure the host's Actor Foundation services explicitly.");
    }
}
