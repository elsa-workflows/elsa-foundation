using CShells.Features;
using CShells.Lifecycle;
using Elsa.Api.Capabilities;
using Elsa.Api.Capabilities.Models;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.AI.Core;
using Elsa.AI.Core.Capabilities;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.AI.Dashboard;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Studio")]
[ManifestFeatureCategory("Assistant")]
[ShellFeature(name: "StudioDashboardAssistant", DisplayName = "Dashboard authoring with the assistant",
    Description = "Authors validated dashboard questions through the configured assistant harness.",
    DependsOn = [typeof(AssistantFeature), "AssistantApi", "ApiCapabilities", "StudioDashboardApi"])]
public class DashboardAssistantFeature : AssistantFeature
{
    public override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        ApiCapabilityRegistration.Add(services, new ApiCapabilityDeclaration("elsa.api.studio-dashboard-authoring", 1,
            [new("assistant-bootstrap", "_elsa/assistant/bootstrap"), new("assistant-sessions", "_elsa/assistant/sessions")], "StudioDashboardAssistant"));
        services.AddDashboardAuthoring();

        // A shell may copy the parent's descriptors. Bind exactly one check to this collection.
        foreach (var registration in services.Where(descriptor => !descriptor.IsKeyedService &&
                     descriptor.ServiceType == typeof(IShellInitializer) &&
                     descriptor.ImplementationInstance is DashboardAssistantRegistrationCheck).ToArray())
            services.Remove(registration);
        services.AddSingleton<IShellInitializer>(new DashboardAssistantRegistrationCheck(services));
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
        services.ValidateDashboardAuthoring();
        return Task.CompletedTask;
    }
}
