using CShells.Features;
using CShells.Lifecycle;
using Elsa.Activities;
using Elsa.PacedCalls.Core;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.PacedCalls;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Paced calls")]
[ShellFeature(name: "PacedCalls", DisplayName = "Paced Calls",
    Description = "Sends calls to external endpoints no faster than they can take, over all workflows and hosts together, and holds them during an outage.",
    DependsOn = ["WorkflowsRuntimeHosting"])]
public sealed class PacedCallsFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddActivityKeys(SendPacedCall.KeyPrefix, tracksResumption: true);
        services.AddActivity<SendPacedCall>(options => options.UsesKeys(SendPacedCall.KeyPrefix));
        services.AddJob<CallToHandOver, HandOverResult, HandOverPacedCall>(SendPacedCall.HandOver);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(host => new PacedEndpoints(host.GetServices<PacedEndpointRegistration>()));
        services.AddSingleton<PacedCallHandBack>();
        services.AddSingleton<PacedCallSender>();
        services.AddSingleton<EndpointHealth>();
        services.AddSingleton<BacklogMetrics>();
        services.AddSingleton<PacedCallWorker>();
        // Inside the engine's lifetime, which starts earlier in the same phase and stops later.
        services.AddShellInitializer<StartPacedCalls>(LifecyclePhase.Start, order: 110);
        services.AddShellTerminator<StopPacedCalls>(LifecyclePhase.Start, order: 110);
    }
}
