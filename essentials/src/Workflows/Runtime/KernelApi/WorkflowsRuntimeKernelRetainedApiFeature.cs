using CShells.AspNetCore.Features;
using CShells.Features;
using Elsa.Api.Capabilities.Contracts;
using Elsa.Api.Capabilities.Extensions;
using Elsa.Api.Capabilities.Models;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Contracts;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Runtime.KernelHost;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>Selects the Workflow Runtime HTTP API served by the built-in workflow kernel.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Workflows")]
[ManifestFeatureCategory("Runtime")]
[ManifestFeatureCategory("API")]
[ShellFeature(
    name: FeatureName,
    DisplayName = "Workflows Runtime Retained Kernel API",
    Description = "Serves executable inspection and kernel workflow runs, history and operations through the Workflow Runtime API.",
    DependsOn = new object[] { WorkflowsRuntimeKernelFeature.FeatureName, "ApiCapabilities" })]
public sealed class WorkflowsRuntimeKernelRetainedApiFeature : IWebShellFeature, IPostConfigureShellServices
{
    public const string FeatureName = "WorkflowsRuntimeKernelRetainedApi";

    /// <summary>
    /// The runtime capability link that says this host's member paths split on '.': it cannot name a member that contains
    /// a dot or is empty. Studio's data chooser refuses such a name while authoring, as publishing would.
    /// </summary>
    public const string MemberPathsSplitOnDotRelation = "member-paths-split-on-dot";

    // Keep historic endpoint ownership and capability contributor identities stable.
    internal const string RouteOwner = "WorkflowsRuntimeKernelApi";

    internal const string CapabilityId = "elsa.api.runtime";

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddRetainedRuntimeHttpServices();
        RuntimeHttpInspectionServices.AddExecutableInspectionServices(services);
        RuntimeHttpInspectionServices.AddRunInspectionServices(services);
        services.AddDataProtection();
        services.TryAddScoped<IPublishedActivityTestRunReader, KernelPublishedActivityTestRunReader>();
    }

    public void PostConfigureServices(IServiceCollection services)
    {
        ConfigureKernelServices(services);
        services.AddScoped<IWorkflowRetainedRunSource>(serviceProvider => serviceProvider.GetRequiredService<KernelRunReader>());
        ApiCapabilityLink[] links =
        [
            new("workflow-executables", "runtime/workflows/executables"),
            new("workflow-executable", "runtime/workflows/executables/{artifactId}", templated: true),
            new("workflow-executable-provenance", "runtime/workflows/executables/{artifactId}/provenance", templated: true),
            new("workflow-activation-slots", "runtime/workflows/activation-slots/{definitionId}", templated: true),
            new("workflow-activation-slot", "runtime/workflows/activation-slots/{definitionId}/{slotName}", templated: true),
            new("workflow-instances", "runtime/workflows/instances"),
            new("workflow-instances-page", "runtime/workflows/instances/page"),
            new("workflow-instance", "runtime/workflows/instances/{workflowExecutionId}", templated: true),
            new("activity-executions", "runtime/workflows/instances/{workflowExecutionId}/activity-executions", templated: true),
            new("activity-execution", "runtime/workflows/instances/{workflowExecutionId}/activity-executions/{activityExecutionId}", templated: true),
            new("activity-execution-value-evidence", "runtime/workflows/instances/{workflowExecutionId}/activity-executions/{activityExecutionId}", templated: true),
            new("activity-execution-value-payload", "runtime/workflows/instances/{workflowExecutionId}/activity-executions/{activityExecutionId}/value-evidence/{evidenceId}/payload", templated: true),
            new("runtime-persistence-mode", KernelPersistenceMode.Route),
            new("runtime-activation-strategies", KernelActivationStrategies.Route),
            // Native member paths split on '.', so publishing refuses a member that contains a dot or is empty
            // (NativeExecutableMapper.RequireSegment). Studio reads this link to refuse such a name while authoring (#6692).
            // It states a fact about this host and is never followed; its href only names where the refusal happens. It sits
            // here because the kernel host features advertise their runtime routes through this feature: a kernel shell
            // without it would only lose the authoring-time warning, and publishing still refuses such a member.
            new(MemberPathsSplitOnDotRelation, "runtime/workflows/executables")
        ];
        services.AddApiCapability(new ApiCapabilityDeclaration(CapabilityId, 1, links, FeatureName));
        services.AddApiCapabilitySource<OptionalRuntimeRoutesCapability>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment)
    {
        var (execute, delete, inputSources) = GetOptionalRoutes(endpoints.ServiceProvider);
        RuntimeHttpApi.MapRetainedEndpoints(endpoints, execute, delete, inputSources);
        KernelPersistenceMode.Map(endpoints);
        KernelActivationStrategies.Map(endpoints);
        KernelHistoryStream.Map(endpoints);
        KernelParkRecovery.Map(endpoints);
        KernelRunCancellation.Map(endpoints);
        KernelParkInspection.Map(endpoints);
        KernelRecordedValueEndpoints.Map(endpoints);
    }

    private static void ConfigureKernelServices(IServiceCollection services)
    {
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(KernelRuns) && !descriptor.IsKeyedService))
            throw new InvalidOperationException(
                $"The {FeatureName} feature needs the host's {nameof(KernelRuns)} registration.");
        services.AddScoped<KernelRunReader>();
        services.AddScoped<KernelRunInspection>();
        services.AddScoped<KernelRunManagementAccess>();
        services.TryAddScoped<IRuntimePreparedStandaloneRunReader, KernelPreparedStandaloneRunReader>();
        services.AddScoped<KernelActivityTimeline>();
        services.AddScoped<KernelStepNames>();
        services.AddScoped<KernelHistoryCursor>();
        services.AddScoped<KernelPlaybackCursor>();
        services.AddApiCapabilitySource<KernelHistoryCapabilitySource>();
        services.AddScoped<KernelRecordedValues>();
        services.AddScoped<IActivityExecutionValuePayloadReader>(provider => provider.GetRequiredService<KernelRecordedValues>());
        services.AddApiCapabilitySource<KernelParkInspectionCapabilitySource>();
        AddKernelService(typeof(IWorkflowInstanceListService), typeof(KernelWorkflowInstanceListService));
        AddKernelService(typeof(IWorkflowInstanceDetailsService), typeof(KernelWorkflowInstanceDetailsService));
        AddKernelService(typeof(IActivityExecutionBrowseSource), typeof(KernelActivityExecutionBrowseSource));
        AddKernelService(typeof(IActivityExecutionInspectionService), typeof(KernelActivityExecutionInspectionService));
        AddKernelService(typeof(IRuntimeHistoryReader), typeof(KernelRuntimeHistoryReader));
        AddKernelService(typeof(IRuntimeHistoryOccurrencePageReader), typeof(KernelPlaybackPageReader));
        if (services.Any(descriptor => descriptor.ServiceType == typeof(KernelOperatorIngress) && !descriptor.IsKeyedService))
        {
            AddKernelService(typeof(IWorkflowInstanceDeletionService), typeof(KernelWorkflowInstanceDeletionService));
            services.TryAddSingleton<SelectedRunDeletionAvailable>();
            services.TryAddScoped<KernelParkRecovery>();
            services.TryAddScoped<KernelRecoveryIterationPaths>();
            services.AddApiCapabilitySource<KernelParkRecoveryCapabilitySource>();
            services.TryAddScoped<KernelRunCancellation>();
            services.AddApiCapabilitySource<KernelRunCancellationCapabilitySource>();
        }
        AddKernelService(typeof(IWorkflowExecutableRetentionReader),
            typeof(KernelWorkflowExecutableRetentionReader));

        void AddKernelService(Type service, Type kernelImplementation)
        {
            if (services.Any(descriptor => descriptor.ServiceType == service && !descriptor.IsKeyedService))
                throw new InvalidOperationException(
                    $"The {FeatureName} feature serves the shell's {service.Name} from the kernel, and this shell registers another. " +
                    $"One implementation serves per shell: remove that registration, or leave the {FeatureName} feature out of the shell.");
            services.AddScoped(service, kernelImplementation);
        }
    }

    private static (bool Execute, bool Delete, bool InputSources) GetOptionalRoutes(IServiceProvider services)
    {
        var available = services.GetRequiredService<IServiceProviderIsService>();
        return (available.IsService(typeof(IWorkflowExecutionStartService)),
            available.IsService(typeof(SelectedRunDeletionAvailable)),
            services.GetService<IPermissionCatalog>()?.Find(WorkflowRuntimePermissions.WorkflowPublishingRead) is not null);
    }

    private sealed class SelectedRunDeletionAvailable;

    private sealed class OptionalRuntimeRoutesCapability(IServiceProvider services) : IApiCapabilitySource
    {
        public ValueTask<IReadOnlyCollection<ApiCapabilityDeclaration>> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
        {
            var (execute, delete, inputSources) = GetOptionalRoutes(services);
            var links = new List<ApiCapabilityLink>();
            if (execute)
                links.Add(new("workflow-execute", "runtime/workflows/executables/{artifactId}/execute", templated: true));
            if (inputSources)
                links.Add(new("workflow-executable-input-sources",
                    "runtime/workflows/executables/{artifactId}/source-references/{sourceReferenceId}/input-sources", templated: true));
            if (delete)
                links.Add(new("workflow-instance-delete", "runtime/workflows/instances/{workflowExecutionId}", templated: true));
            return ValueTask.FromResult<IReadOnlyCollection<ApiCapabilityDeclaration>>(links.Count == 0
                ? []
                : [new(CapabilityId, 1, links, FeatureName)]);
        }
    }
}
