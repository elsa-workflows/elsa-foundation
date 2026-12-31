using CShells.AspNetCore.Features;
using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Studio.Core.Attributes;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Elsa.Studio.ConsoleStream;

/// <remarks>
/// The console-log-streaming host (capture, SignalR hub, HTTP endpoints) is hosted on the application
/// root rather than in this shell feature — see <c>Program.cs</c> and
/// <see cref="ConsoleStreamStudioServiceCollectionExtensions.AddConsoleStreamStudioHostIfEnabled"/>. As a
/// consequence the feature must be enabled in <c>shells.json</c> at startup for the hub to be hosted;
/// enabling it only at runtime contributes the UI module but does not host the backend hub.
/// </remarks>
[ManifestRuntimeKind(ElsaRuntimeKinds.Studio)]
[ManifestExtension("capabilityGroupId", "elsa.console-stream")]
[ManifestFeatureCategory("Studio")]
[ManifestFeatureCategory("Diagnostics")]
[ManifestFeatureCategory("Console")]
[StudioModule("console-stream", "Console stream", "navigation", "routes", "panels", "console-stream", "signalr", "diagnostics")]
[ShellFeature(
    name: "ConsoleStream",
    DisplayName = "Console stream",
    Description = "Contributes a live console panel to Elsa Studio that streams console logs from the server backend."
)]
public sealed class ConsoleStreamStudioFeature : IWebShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment)
    {
        // Intentionally empty: the console-log-streaming hub is mapped on the application root
        // (see Program.cs / MapConsoleStreamStudioIfEnabled), not within the shell's route scope.
    }
}
