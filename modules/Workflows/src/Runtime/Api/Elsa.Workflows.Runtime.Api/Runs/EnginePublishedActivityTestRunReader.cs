using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Api.ValueAccess;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;

namespace Elsa.Workflows.Runtime.Api;

internal sealed class EnginePublishedActivityTestRunReader(EngineRunReader runs, EngineActivityTimeline timeline,
    IActivityInspectionContextAsync authorization, EngineRunInspection inspection, WorkflowValueAccessAudit audit) : IPublishedActivityTestRunReader
{
    public async ValueTask<PublishedActivityTestRunEvidence?> ReadAsync(WorkflowTestScopeRecord scope,
        ActivityTestRunSource source, CancellationToken cancellationToken)
    {
        if (await runs.GetActivityTestAsync(scope, source, cancellationToken) is not { } run ||
            !await authorization.CanInspectStructureAsync(run.State, cancellationToken))
            return null;

        string? outerId = null;
        if (run.Executable is { } executable &&
            await timeline.OpenAsync(run, upperRevision: null, activity: null, cancellationToken) is { } snapshot)
        {
            var roots = snapshot.Activities.Browse(new ActivityExecutionBrowseQuery(run.State.WorkflowExecutionId,
                limit: 1, offset: 0, executableNodeId: executable.RootActivity.ExecutableNodeId));
            outerId = roots.Items.FirstOrDefault()?.Execution.ActivityExecutionId;
        }

        if (!await authorization.CanInspectSensitiveValuesAsync(run.State, cancellationToken) ||
            await runs.ReadTerminalOutputAsync(run, includeValues: true, cancellationToken) is not { Values: { } bytes })
            return new(run.State, outerId, null, null);

        await audit.RunOpenedAsync(run.State, cancellationToken);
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
