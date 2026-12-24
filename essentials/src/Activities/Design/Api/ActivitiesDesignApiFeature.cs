using CShells.AspNetCore.Features;
using CShells.Features;
using Elsa.Activities.Design.Api.Authorization;
using Elsa.Activities.Design.Api.Capabilities;
using Elsa.Activities.Design.Api.Commands;
using Elsa.Activities.Design.Api.Contracts;
using Elsa.Activities.Design.Api.Handlers;
using Elsa.Activities.Design.Api.Services;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Options;
using Elsa.Activities.Design.Core.Services;
using Elsa.Activities.Design.Core.Stores;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Api.AspNetCore;
using Elsa.Api.Capabilities.Extensions;
using Elsa.Api.Capabilities.Contracts;
using Elsa.Events.Core.Extensions;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Mediator.Core.Extensions;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MinimalEndpoints;

namespace Elsa.Activities.Design.Api;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Design")]
[ManifestFeatureCategory("API")]
[ShellFeature(
    name: "ActivitiesDesignApi",
    DisplayName = "Activities Design API",
    Description = "Contains endpoints to manage data in the Activities Design Domain",
    DependsOn = new object[] { "ApiCapabilities", "Expressions", "WorkflowDesignValidations" }
)]
public class ActivitiesDesignApiFeature : IWebShellFeature
{
    private static readonly string ProcessDependencyCursorSigningKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    public ActivityAvailabilityOptions ActivityAvailability { get; set; } = new();
    [ManifestSetting(Secret = true)]
    public string? DependencyCursorSigningKey { get; set; }
    public int DependencyDefaultPageSize { get; set; } = 100;
    public int DependencyMaximumPageSize { get; set; } = 500;
    public TimeSpan ForkReservationLifetime { get; set; } = TimeSpan.FromMinutes(15);
    public TimeSpan ForkReservationRetention { get; set; } = TimeSpan.FromDays(1);

    public virtual void ConfigureServices(IServiceCollection services)
    {
        services.AddElsaEndpoints();
        var assembly = GetType().Assembly;

        services.AddHttpContextAccessor();
        services.AddDynamicEndpointApiExplorerRefresh();
        services.TryAddScoped<HttpContextActivityDesignAuthorizationContext>();
        services.TryAddScoped<IActivityAuthoringContextAsync>(sp => sp.GetRequiredService<HttpContextActivityDesignAuthorizationContext>());
        services.TryAddScoped<IActivityDependencyContextAsync>(sp => sp.GetRequiredService<HttpContextActivityDesignAuthorizationContext>());
        services.EnsureReplacementContract<IActivityAuthoringContextAsync, HttpContextActivityDesignAuthorizationContext>();
        services.EnsureReplacementContract<IActivityDependencyContextAsync, HttpContextActivityDesignAuthorizationContext>();
        services.AddOptions<ActivityAvailabilityOptions>()
            .Configure(options => ApplyFeatureOptions(ActivityAvailability, options))
            .PostConfigure<IEnumerable<RuntimeActivityExclusion>>(ApplyRuntimeExclusions);
        services.TryAddSingleton<IActivityAvailabilityEvaluator>(sp =>
            new DefaultActivityAvailabilityEvaluator(sp.GetRequiredService<IOptions<ActivityAvailabilityOptions>>().Value));
        services.TryAddSingleton<IActivityAvailabilityDiagnosticsProjector, DefaultActivityAvailabilityDiagnosticsProjector>();
        services.TryAddSingleton<IActivityAvailabilitySettingsStore, InMemoryActivityAvailabilitySettingsStore>();
        services.TryAddScoped<ActivityUpgradePlanner>();
        services.TryAddScoped<IActivityUpgradePlanner>(sp => sp.GetRequiredService<ActivityUpgradePlanner>());
        services.TryAddScoped<IActivityUpgradePlanRefresher>(sp => sp.GetRequiredService<ActivityUpgradePlanner>());
        services.TryAddScoped<IActivityUpgradeDiffBuilder, ActivityUpgradeDiffBuilder>();
        services.TryAddScoped<IActivityProviderRegistry, ActivityProviderRegistry>();
        services.TryAddSingleton<IActivityContractCapabilityCatalog, ExpressionActivityContractCapabilityCatalog>();
        services.TryAddSingleton<ActivityContractAuthoringValidator>();
        services.TryAddSingleton<IActivityTypeKeyPolicy, DefaultActivityTypeKeyPolicy>();
        services.TryAddScoped<IActivityDraftValidator, ActivityDraftValidator>();
        DataSelectionDraftValidationRegistration.Register(services);
        services.TryAddScoped<ActivityDataSelectionContextService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IApiCapabilitySource, ActivityDataSelectionApiCapabilitySource>());
        services.TryAddSingleton<IActivityVersionDiffer, ActivityVersionDiffer>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<ActivityTokenSigningOptions>().Configure(options =>
            options.SigningKey = string.IsNullOrWhiteSpace(DependencyCursorSigningKey)
                ? ProcessDependencyCursorSigningKey
                : DependencyCursorSigningKey);
        services.AddOptions<ActivityDependencyReaderOptions>().Configure(options =>
        {
            options.DefaultPageSize = DependencyDefaultPageSize;
            options.MaximumPageSize = DependencyMaximumPageSize;
        });
        services.TryAddSingleton<IActivityDependencyCursorCodec, HmacActivityDependencyCursorCodec>();
        services.TryAddSingleton<IActivityManagementCursorCodec, HmacActivityManagementCursorCodec>();
        services.TryAddSingleton<IActivityForkCandidateIdCodec, HmacActivityForkCandidateIdCodec>();
        services.AddOptions<ActivityForkReservationOptions>().Configure(options =>
        {
            options.Lifetime = ForkReservationLifetime;
            options.Retention = ForkReservationRetention;
        });
        services.TryAddScoped<ActivityDependencyReader>();
        services.TryAddScoped<ReusableActivityAuthoringService>();
        services.TryAddScoped<ActivityForkService>();
        services.TryAddScoped<ActivityDefinitionManagementProjectionService>();
        services.TryAddScoped<ActivityContractProposalService>();
        services.TryAddScoped<IActivityCatalogExporter, ActivityCatalogExporter>();
        services.TryAddScoped<ActivityVersionLifecycleService>();
        services.TryAddScoped<ActivityDefinitionRecommendationService>();
        services.TryAddScoped<ActivityVersionDiffService>();
        services.TryAddScoped<ActivityAvailabilityOperations>();
        services.TryAddScoped<ActivityAuthoringCapabilitiesReader>();
        services.TryAddScoped<ActivityAuthoringCatalogReader>();
        services.TryAddScoped<RecommendedActivityDefinitionReader>();
        services.TryAddScoped<ActivityUpgradeOperations>();

        // The operation seams the endpoint classes dispatch to. Registered against the concrete
        // services so a replacement of either registration keeps the other coherent.
        services.TryAddScoped<IActivityDependencyReader>(sp => sp.GetRequiredService<ActivityDependencyReader>());
        services.TryAddScoped<IReusableActivityAuthoringService>(sp => sp.GetRequiredService<ReusableActivityAuthoringService>());
        services.TryAddScoped<IActivityForkService>(sp => sp.GetRequiredService<ActivityForkService>());
        services.TryAddScoped<IActivityDefinitionManagementProjectionService>(sp => sp.GetRequiredService<ActivityDefinitionManagementProjectionService>());
        services.TryAddScoped<IActivityContractProposalService>(sp => sp.GetRequiredService<ActivityContractProposalService>());
        services.TryAddScoped<IActivityVersionLifecycleService>(sp => sp.GetRequiredService<ActivityVersionLifecycleService>());
        services.TryAddScoped<IActivityDefinitionRecommendationService>(sp => sp.GetRequiredService<ActivityDefinitionRecommendationService>());
        services.TryAddScoped<IActivityVersionDiffService>(sp => sp.GetRequiredService<ActivityVersionDiffService>());
        services.TryAddScoped<IActivityAvailabilityOperations>(sp => sp.GetRequiredService<ActivityAvailabilityOperations>());
        services.TryAddScoped<IActivityAuthoringCapabilitiesReader>(sp => sp.GetRequiredService<ActivityAuthoringCapabilitiesReader>());
        services.TryAddScoped<IActivityAuthoringCatalogReader>(sp => sp.GetRequiredService<ActivityAuthoringCatalogReader>());
        // The actor-gated catalog other domains read through Activities Design Core. One implementation per shell:
        // a duplicate fails startup rather than resolving last-write-wins.
        // Rejected at configuration as well as at startup: the startup task runs only where the Tasks feature is composed.
        ActivityAuthoringCatalogStartupTask.Validate(services);
        services.TryAddScoped<IActivityAuthoringCatalog, HttpActivityAuthoringCatalog>();
        AddCatalogValidator(services);
        services.TryAddScoped<IRecommendedActivityDefinitionReader>(sp => sp.GetRequiredService<RecommendedActivityDefinitionReader>());
        services.TryAddScoped<IActivityUpgradeOperations>(sp => sp.GetRequiredService<ActivityUpgradeOperations>());
        services.TryAddSingleton<IActivityVersionSelectionPolicy, DefaultActivityVersionSelectionPolicy>();
        services.TryAddScoped<IActivityFeatureAttributionResolver, ActivityFeatureAttributionResolver>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IBuiltInAuthoringDescriptorProvider, IntrinsicAuthoringDescriptorProvider>());

        // The owner's failure services are keyed so hosts composing several modules keep each
        // module's own error shapes; the endpoint pipeline falls back to unkeyed registrations.
        services.TryAddKeyedSingleton<IEndpointProblemWriter, Endpoints.ActivitiesDesignProblemWriter>(ActivitiesDesignApi.OwnerId);
        services.TryAddKeyedSingleton<IEndpointFaultRenderer, Endpoints.ActivitiesDesignFaultRenderer>(ActivitiesDesignApi.OwnerId);

        services.AddEventHandlersFrom(assembly);
        services.AddCommandHandlersFrom(assembly);
        services.AddRequestHandlersFrom(assembly);
        services.AddApiCapability(ActivityDesignApiCapabilities.StaticDeclaration);
        services.AddPermissionContributor<ActivityDesignPermissionContributor>();
        services.ConfigureHttpJsonOptions(options =>
        {
            if (!options.SerializerOptions.TypeInfoResolverChain.Any(resolver => resolver is ActivitiesDesignJsonTypeInfoResolver))
                options.SerializerOptions.TypeInfoResolverChain.Insert(0, new ActivitiesDesignJsonTypeInfoResolver());
        });
    }

    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment) =>
        ActivitiesDesignApi.MapActivitiesDesignApi(endpoints);

    // Shells copy parent descriptors. The validator owns only the configuring collection, so a child shell checks its own
    // registrations and repeated configuration keeps one validator.
    private static void AddCatalogValidator(IServiceCollection services)
    {
        if (services.LastOrDefault(item => item.ServiceType == typeof(ActivityAuthoringCatalogStartupTask))
                ?.ImplementationInstance is not ActivityAuthoringCatalogStartupTask validator || !validator.Owns(services))
            validator = new ActivityAuthoringCatalogStartupTask(services);
        services.RemoveAll<ActivityAuthoringCatalogStartupTask>();
        services.AddSingleton(validator);
        foreach (var previous in services.Where(item => item.ServiceType == typeof(Elsa.Tasks.Core.IStartupTask)
                     && (item.ImplementationInstance is ActivityAuthoringCatalogStartupTask
                         || item.ImplementationType == typeof(ActivityAuthoringCatalogStartupTask))).ToArray())
            services.Remove(previous);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Elsa.Tasks.Core.IStartupTask>(validator));
    }

    private static void ApplyRuntimeExclusions(ActivityAvailabilityOptions options, IEnumerable<RuntimeActivityExclusion> exclusions)
    {
        foreach (var exclusion in exclusions.Where(exclusion => exclusion.ActivityTypeKeys.Count > 0))
        {
            options.Sets[exclusion.SetName] = [.. exclusion.ActivityTypeKeys];
            if (!string.IsNullOrWhiteSpace(exclusion.Reason))
                options.SetReasons[exclusion.SetName] = exclusion.Reason;
            if (!options.Exclude.Sets.Contains(exclusion.SetName, StringComparer.Ordinal))
                options.Exclude.Sets = [.. options.Exclude.Sets, exclusion.SetName];
        }
    }

    private static void ApplyFeatureOptions(ActivityAvailabilityOptions? source, ActivityAvailabilityOptions target)
    {
        if (source is null)
            return;

        if (source.Sets is { Count: > 0 })
            target.Sets = new Dictionary<string, string[]>(source.Sets, StringComparer.Ordinal);
        if (source.SetReasons is { Count: > 0 })
            target.SetReasons = new Dictionary<string, string>(source.SetReasons, StringComparer.Ordinal);

        ApplyRuleSet(source.Include, target.Include);
        ApplyRuleSet(source.Exclude, target.Exclude);
    }

    private static void ApplyRuleSet(ActivityAvailabilityRuleSet? source, ActivityAvailabilityRuleSet target)
    {
        if (source is null)
            return;

        if (source.ActivityTypes is { Length: > 0 })
            target.ActivityTypes = source.ActivityTypes;

        if (source.Sets is { Length: > 0 })
            target.Sets = source.Sets;
    }
}
