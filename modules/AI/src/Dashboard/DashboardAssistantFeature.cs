using CShells.Features;
using CShells.Lifecycle;
using Elsa.Studio.Dashboard.Core.Query;
using Elsa.Api.Capabilities;
using Elsa.Api.Capabilities.Extensions;
using Elsa.Api.Capabilities.Models;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Studio.Dashboard.Core.Authoring;
using Elsa.Studio.Dashboard.Core.Resources;
using Elsa.AI.Core;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.AI.Dashboard;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Studio")]
[ManifestFeatureCategory("Assistant")]
[ShellFeature(name: "StudioDashboardAssistant", DisplayName = "Dashboard authoring with the assistant",
    Description = "Authors validated dashboard questions through the configured assistant harness.",
    DependsOn = [typeof(AssistantFeature), "AssistantApi", typeof(ApiCapabilitiesFeature), "StudioDashboardApi"])]
public class DashboardAssistantFeature : AssistantFeature
{
    public override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddApiCapability(new ApiCapabilityDeclaration("elsa.api.studio-dashboard-authoring", 1,
            [new("assistant-bootstrap", "_elsa/assistant/bootstrap"), new("assistant-sessions", "_elsa/assistant/sessions")], "StudioDashboardAssistant"));
        services.TryAddScoped<IDashboardAuthoringService, AssistantDashboardAuthoringService>();
        services.TryAddScoped<DashboardAssistantAccess>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantContextProvider, DashboardAuthoringContextProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAssistantCapabilityProvider, DashboardAssistantCapabilityProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, DashboardDatasetTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, DashboardQuestionTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, DashboardClarificationTool>());
        var validation = new DashboardAssistantRegistrationCheck(services);
        services.AddSingleton<IShellInitializer>(validation);
    }
}

internal sealed class DashboardAssistantCapabilityProvider : IAssistantCapabilityProvider
{
    public ValueTask<IReadOnlyCollection<AssistantCapability>> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyCollection<AssistantCapability>>([
            new("dashboards.authoring", DashboardAssistantProtocol.ModuleId, "Author dashboard questions",
                "Clarifies and proposes supported declarative questions. Native Preview, Use and Save remain explicit viewer-authorized actions.",
                AssistantCapabilityKind.Answer, AssistantRisk.ReadOnly, ["/questions", "/dashboards"],
                ["studio/questions:read"], [DashboardAssistantProtocol.ContextKind]) { Modes = ["build"] }
        ]);
    }
}

internal sealed class DashboardAssistantRegistrationCheck(IServiceCollection services) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var type in new[] { typeof(IDashboardAuthoringService), typeof(IDashboardActorContext),
                     typeof(IDashboardQueryService), typeof(IDashboardResourceService) })
            if (services.Count(x => x.ServiceType == type) != 1)
                throw new InvalidOperationException($"Dashboard assistant requires exactly one {type.Name} registration.");
        return Task.CompletedTask;
    }
}
