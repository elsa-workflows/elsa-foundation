using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>Runs one published installed activity on its own, as the root of a Test Run (spec 221).</summary>
public static partial class NativeExecutableMapper
{
    /// <summary>The code of a refused test: at the start request, or as the fault of an accepted run whose implementation is gone.</summary>
    internal const string InstalledActivityTestRefusedCode = "activity-test.refused";

    /// <summary>
    /// Why this host cannot run the installed activity a Test Run selected; null when it can, and for every other executable.
    /// A workflow may run on a newer compatible version. A test answers for the exact version it names, so no other runs.
    /// </summary>
    internal static string? InstalledActivityTestRefusal(WorkflowExecutable executable, Elsa.Activities.IActivityRegistry registry)
    {
        var root = executable.RootActivity;
        if (!IsActivityTest(executable) || root.DescriptorType == WellKnownRuntimeActivityConsumers.GraphActivity)
            return null;

        var (type, version) = (root.ActivityType, root.ActivityTypeVersion);
        var selected = registry.Find(type, version) ?? registry.All.FirstOrDefault(registration => registration.Descriptor.Type == type);
        if (selected is null)
            return $"{type} is not installed on this host. Install the package that provides version {version}, then try again.";
        var installed = selected.Descriptor;
        if (installed.Version != version)
            return $"This host runs {type} {installed.Version}, not the selected version {version}. Test version {installed.Version}, or install {version}.";
        return installed is { Kind: Elsa.Activities.ActivityKind.Leaf, SideEffects: Elsa.Activities.SideEffectProfile.ReplaySafe,
                IsTrigger: false, Background: null } && IsPinnedReplaySafe(root)
            ? null
            : $"{type} cannot run on its own. Only an activity that is declared replay-safe and finishes without waiting can. Test it in a workflow.";
    }

    private static bool IsActivityTest(WorkflowExecutable executable) =>
        executable.CompatibilityMetadata.GetValueOrDefault("runtime.scope") == IPublishedActivityTestRunReader.ExecutableScope;

    private static bool IsPinnedReplaySafe(ExecutableNode node) => node.ActivityContract is { } contract
        ? contract.SideEffectProfile == SideEffectProfile.ReplaySafe
        : ReadResultlessRegisteredDescriptor(node)?.SideEffects == Elsa.Activities.SideEffectProfile.ReplaySafe;

    // An accepted run settles as faulted instead of waiting for the implementation to return.
    private static Native.Workflow RefusedInstalledActivityTest(WorkflowExecutable executable, string? definition, string reason)
    {
        var root = executable.RootActivity;
        return new(executable.Identity.ArtifactId, new Native.Node(root.ExecutableNodeId, typeof(Native.RegisteredLeaf))
        {
            DeclaredActivityType = root.ActivityType,
            Hosted = new(root.ActivityType),
            PreExecutionRefusal = new(InstalledActivityTestRefusedCode, reason)
        }, definition: definition ?? executable.Identity.DefinitionId)
        {
            ExecutableSelection = JsonSerializer.Serialize(executable.Identity)
        };
    }

    private static Dictionary<string, string> OutputPaths(ExecutableNode node) =>
        node.ActivityContract?.Result.Projections.Values.ToDictionary(output => output.Key,
            output => output.Path == "$" ? "" : output.Path, StringComparer.Ordinal) ?? [];
}
