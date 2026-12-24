using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;

namespace Elsa.Workflows.Runtime.KernelApi;

internal sealed class KernelPublishedActivityTestRunReader(KernelRunReader runs, KernelActivityTimeline timeline,
    IActivityInspectionContextAsync authorization, KernelRunInspection inspection) : IPublishedActivityTestRunReader
{
    public async ValueTask<PublishedActivityTestRunEvidence?> ReadAsync(WorkflowTestScopeRecord scope, string artifactId,
        string definitionId, string versionId, CancellationToken cancellationToken)
    {
        if (await runs.GetPublishedActivityTestAsync(scope, artifactId, definitionId, versionId, cancellationToken) is not { } run ||
            !await authorization.CanInspectStructureAsync(run.State, cancellationToken))
            return null;

        string? outerId = null;
        if (run.Executable is { } executable &&
            await timeline.OpenAsync(run, upperRevision: null, activity: null, cancellationToken) is { } snapshot)
        {
            var roots = await snapshot.Activities.BrowseAsync(new ActivityExecutionBrowseQuery(run.State.WorkflowExecutionId,
                limit: 1, offset: 0, executableNodeId: executable.RootActivity.ExecutableNodeId), cancellationToken);
            outerId = roots.Items.FirstOrDefault()?.Execution.ActivityExecutionId;
        }

        if (!await authorization.CanInspectSensitiveValuesAsync(run.State, cancellationToken) ||
            await runs.ReadTerminalOutputAsync(run, includeValues: true, cancellationToken) is not { Values: { } bytes })
            return new(run.State, outerId, null, null);

        var record = JsonNode.Parse(bytes)!;
        if (run.Executable is { } tested && record["outputs"] is JsonObject recorded)
            foreach (var (name, value) in await inspection.ReadStoredActivityOutputsAsync(run, tested.RootActivity.ExecutableNodeId, cancellationToken))
                recorded[name] = JsonSerializer.SerializeToNode(value);
        var result = JsonSerializer.SerializeToElement(record);
        return result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("outputs", out var outputs) && outputs.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("outcome", out var outcome) && outcome.ValueKind == JsonValueKind.String
            ? new(run.State, outerId, outputs, outcome.GetString())
            : new(run.State, outerId, null, null);
    }
}
