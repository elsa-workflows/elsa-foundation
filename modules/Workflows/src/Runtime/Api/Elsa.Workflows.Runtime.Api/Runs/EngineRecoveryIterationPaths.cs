using System.Text.Json;
using Elsa.Activities;
using Elsa.Primitives.Versioning;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Engine.Model;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.Api;

internal sealed record RecoveryIterationPosition(string ActivityId, long Position);

/// <summary>Projects optional display evidence from the exact published material and the run's retained frames.</summary>
internal sealed class EngineRecoveryIterationPaths(IServiceProvider services)
{
    internal EngineParkRecovery.ActivityRetry[] Project(EngineRunReader.Run run, NativeState state,
        EngineParkRecovery.ActivityRetry[] retries)
    {
        if (run.Executable is not { } executable || !HasExactMaterial(run, executable) ||
            services.GetService<IActivityRegistry>() is not { } registry)
            return retries;

        var segments = new Dictionary<string, RecoveryIterationPosition?>(StringComparer.Ordinal);
        return [.. retries.Select(retry =>
        {
            var path = PathFor(retry.ActivityExecutionId);
            return path.Count == 0 ? retry : retry with { IterationPath = path };
        })];

        List<RecoveryIterationPosition> PathFor(string selection)
        {
            var path = new List<RecoveryIterationPosition>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            if (!state.Frames.TryGetValue(selection, out var child) || child.Id != selection) return path;

            while (child.Parent is { } parentId)
            {
                if (!visited.Add(child.Id) || !state.Frames.TryGetValue(parentId, out var parent) || parent.Id != parentId)
                    return [];

                if (!segments.TryGetValue(child.Id, out var segment))
                    segments[child.Id] = segment = PositionOf(executable, registry, parent, child);

                if (segment is not null) path.Add(segment);
                child = parent;
            }

            if (child.Node != executable.RootActivity.ExecutableNodeId) return [];
            path.Reverse();
            return path;
        }
    }

    private RecoveryIterationPosition? PositionOf(WorkflowExecutable executable, IActivityRegistry registry, Frame owner, Frame child)
    {
        if (!executable.NodesById.TryGetValue(owner.Node, out var node) ||
            !node.ChildSlots.SelectMany(slot => slot.Activities).Any(item => item.ExecutableNodeId == child.Node) ||
            registry.Find(node.ActivityType, node.ActivityTypeVersion) is not { Unavailable: null } registration ||
            registration.Descriptor.Type != node.ActivityType ||
            !SemVer.TryParse(node.ActivityTypeVersion, out var pinned) ||
            !SemVer.TryParse(registration.Descriptor.Version, out var installed) || !installed.Equals(pinned))
            return null;

        return InstalledComposites.ProjectRecoveryPosition(services, registration, owner, child) is { } position
            ? new(owner.Node, position)
            : null;
    }

    private static bool HasExactMaterial(EngineRunReader.Run run, WorkflowExecutable executable)
    {
        try
        {
            using var header = JsonDocument.Parse(run.View.Header.TypeData);
            return header.RootElement.ValueKind == JsonValueKind.Object &&
                header.RootElement.TryGetProperty("ExecutableSelection", out var selection) &&
                selection.ValueKind == JsonValueKind.String &&
                NativeExecutableMapper.ReadMaterialSelection(selection.GetString(), run.Header.Workflow) == executable.Identity;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
