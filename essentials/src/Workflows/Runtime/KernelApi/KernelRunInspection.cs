using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Foundation.Contracts;
using Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>Reads the effective mode and workflow variables from the same committed Native checkpoint.</summary>
internal sealed class KernelRunInspection(KernelRuns runs)
{
    internal async ValueTask<(PersistenceMode? Mode, VariableFrameState? Variables)> ReadAsync(
        KernelRunReader.Run run, CancellationToken cancellationToken)
    {
        if (run.Header.Model != NativeExecutionModel.ModelKey) return default;

        // A published activity's Test Run holds the activity's own variables, not the workflow's.
        var executable = run.Header.TestStart?.SourceKind == IPublishedActivityTestRunReader.SourceKind ? null : run.Executable;
        if (executable is null && run.Header.Ephemeral) return default;

        try
        {
            var checkpoint = await (run.IsolatedReads ?? runs)
                .ReadCommittedStateAsync(new ActorRef(run.State.WorkflowExecutionId), cancellationToken);
            if (checkpoint?.State is not { } state) return default;

            if (executable is null)
                return JsonSerializer.Deserialize<CommittedMode>(state) is { } metadata
                    ? (ReadMode(metadata.Mode), null)
                    : default;

            if (JsonSerializer.Deserialize<CommittedInspection>(state) is not { } retained)
                return default;
            var variables = retained.Variables is { } committed
                ? ProjectVariables(committed, executable, run.State.WorkflowExecutionId)
                : null;
            return (ReadMode(retained.Mode), variables);
        }
        catch (JsonException)
        {
            return default;
        }
        // The rest of the instance details remain available when a checkpoint read fails transiently.
        catch (Exception error) when (error is TimeoutException or DbException { IsTransient: true })
        {
            cancellationToken.ThrowIfCancellationRequested();
            return default;
        }
    }

    private static PersistenceMode? ReadMode(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined => PersistenceMode.Balanced, // A readable older Native state uses the model's default.
        JsonValueKind.String => value.GetString() switch
        {
            Modes.Durable => PersistenceMode.Durable,
            Modes.Balanced => PersistenceMode.Balanced,
            Modes.Ephemeral => PersistenceMode.Ephemeral,
            _ => null
        },
        _ => null
    };

    private static VariableFrameState ProjectVariables(Dictionary<string, JsonNode?> variables, WorkflowExecutable executable,
        string workflowExecutionId)
    {
        var values = new Dictionary<string, ValueEnvelope>(StringComparer.Ordinal);
        foreach (var declaration in executable.WorkflowVariables)
        {
            values[declaration.VariableKey] = !variables.TryGetValue(NativeExecutableMapper.NativeVariableName(declaration.Name), out var value)
                ? ValueEnvelope.Absent(declaration.Type, declaration.Policy)
                : value is null || value.GetValueKind() == JsonValueKind.Null
                    ? ValueEnvelope.Null(declaration.Type, declaration.Policy)
                    : ValueEnvelope.Inline(declaration.Type, JsonSerializer.SerializeToElement(value), declaration.Policy);
        }

        return new VariableFrameState($"{workflowExecutionId}:{VariableReference.WorkflowScopeId}", VariableReference.WorkflowScopeId,
            workflowExecutionId, parentFrameId: null, VariableFrameKind.Root, values);
    }
    // Decode only the named fields. Published activity Test Runs and unheld artifacts need no variable payload.
    private sealed record CommittedMode(JsonElement Mode);
    private sealed record CommittedInspection(JsonElement Mode, Dictionary<string, JsonNode?>? Variables);
}
