using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Runtime.Core.Contracts;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Stands in for the engine shell's workflow resolver in a test that runs a Native model without a shell.</summary>
internal static class StoredExecutable
{
    /// <summary>The workflow of the artifact <paramref name="executables"/> holds, mapped as a run reopens it, or null when the store has none.</summary>
    public static async ValueTask<Native.Workflow?> MapAsync(IWorkflowExecutableStore executables, Elsa.Activities.IActivityRegistry activityRegistry,
        string artifactId, CancellationToken cancellationToken = default) =>
        await executables.FindAsync(artifactId, cancellationToken) is { } executable
            ? NativeExecutableMapper.MapForRun(executable, EngineHostCapabilities.All, definition: null, activityRegistry)
            : null;
}
