using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Hosting;

namespace Elsa.Workbench.Composition;

/// <summary>Resolves the Workbench store and hardens production runtime settings.</summary>
internal static class WorkbenchRuntimeProfile
{
    internal static void Configure(ConfigurationManager configuration, IHostEnvironment environment, string[] args)
    {
        var features = configuration.GetSection("CShells:Shells:default:Features");
        var hosting = features.GetSection(WorkflowsRuntimeKernelHostingFeature.FeatureName);
        var actors = IsSelected(hosting);

        if (environment.IsProduction())
        {
            if (actors && IsSelected(features.GetSection("WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence")))
                configuration.AddJsonFile("shells.Actor.Production.json", optional: false, reloadOnChange: true);

            // Host-supplied credentials and explicit arguments take precedence over the selected profile.
            configuration.AddEnvironmentVariables().AddCommandLine(args);
        }

        if (!actors || !string.Equals(hosting["Provider"] ?? "SQLite", "SQLite", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(hosting["SqlitePath"]))
            return;

        configuration.AddInMemoryCollection(
        [
            new($"{hosting.Path}:SqlitePath", Path.GetFullPath("elsa-workbench-actors.db", environment.ContentRootPath))
        ]);
    }

    private static bool IsSelected(IConfigurationSection feature) =>
        feature.Exists() && !string.Equals(feature.Value, "false", StringComparison.OrdinalIgnoreCase);
}
