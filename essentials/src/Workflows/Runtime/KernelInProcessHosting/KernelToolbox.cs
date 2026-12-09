using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Native;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>Contributes the kernel's unavailable activity types to a shell's authoring catalog.</summary>
public static class KernelToolbox
{
    /// <summary>The set of installed activities a kernel host does not run yet, for each thing such an activity needs.</summary>
    internal static readonly IReadOnlyDictionary<InstalledActivityGap, string> InstalledSets = new Dictionary<InstalledActivityGap, string>
    {
        [InstalledActivityGap.Waits] = "kernel-installed-waits",
        [InstalledActivityGap.StructureInput] = "kernel-installed-structure-input",
        [InstalledActivityGap.CredentialInput] = "kernel-installed-credential-input",
        [InstalledActivityGap.ConnectionInput] = "kernel-installed-connection-input",
    };

    public static void Register(IServiceCollection services)
    {
        services.AddSingleton(provider => new RuntimeActivityExclusion(NativeActivityCatalog.KernelUnsupportedSet, UnavailableTypes(provider)));
        // An installed .NET activity this host does not run is hidden too, in a set that says why.
        foreach (var (gap, set) in InstalledSets)
            services.AddSingleton(provider => new RuntimeActivityExclusion(set, InstalledGaps(provider, gap))
            {
                Reason = $"This activity {InstalledActivities.Describe(gap)}, which this host does not run for installed activities yet."
            });
    }

    private static IReadOnlyCollection<string> InstalledGaps(IServiceProvider provider, InstalledActivityGap gap) =>
        WorkflowsRuntimeKernelFeature.IsComposedIn(provider) && provider.GetService<InstalledActivities>() is { } installed
            ? [.. installed.Gaps().Where(item => item.Gap == gap).Select(item => item.ActivityTypeKey)]
            : [];

    private static IReadOnlyCollection<string> UnavailableTypes(IServiceProvider provider)
    {
        if (!WorkflowsRuntimeKernelFeature.IsComposedIn(provider))
            return [];

        if (provider.GetService<KernelServing>() is not { } serving)
            return [.. NativeActivityCatalog.Unsupported, .. NativeActivityCatalog.Supported
                .Where(activity => activity.Value == typeof(EvaluateDecision) || activity.Value == typeof(CreateUserTask))
                .Select(activity => activity.Key)];

        var capabilities = serving.Capabilities;
        var unavailable = NativeActivityCatalog.Supported.Where(activity =>
            (!capabilities.HttpEndpoints && activity.Value == typeof(HttpEndpoint)) ||
            (!capabilities.Decisions && activity.Value == typeof(EvaluateDecision)) ||
            (!capabilities.UserTaskWaits && activity.Value == typeof(CreateUserTask)) ||
            (!capabilities.Schedules && (activity.Value == typeof(Kernel.Native.Timer) || activity.Value == typeof(Cron))));

        return [.. NativeActivityCatalog.Unsupported, .. unavailable.Select(activity => activity.Key)];
    }
}
