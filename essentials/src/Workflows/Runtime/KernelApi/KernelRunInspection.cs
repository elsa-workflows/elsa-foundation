using System.Collections.ObjectModel;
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
internal sealed class KernelRunInspection(KernelRuns runs, IRuntimeDurableValueStorageDriverRegistry drivers)
{
    /// <summary>
    /// The workflow outputs that a storage driver keeps, by name, as the run's last commit found them. An output whose driver
    /// cannot read it is left out.
    /// </summary>
    internal ValueTask<IReadOnlyDictionary<string, JsonElement>> ReadStoredOutputsAsync(KernelRunReader.Run run, CancellationToken cancellationToken) =>
        ReadStoredValuesAsync(run, Burst.OutputLocation, cancellationToken);

    /// <summary>As <see cref="ReadStoredOutputsAsync"/>, for the outputs of the reusable activity that a published activity's Test Run runs.</summary>
    internal ValueTask<IReadOnlyDictionary<string, JsonElement>> ReadStoredActivityOutputsAsync(KernelRunReader.Run run, string activityNodeId,
        CancellationToken cancellationToken) => ReadStoredValuesAsync(run, $"{Burst.ResultLocation}{activityNodeId}/", cancellationToken);

    private async ValueTask<IReadOnlyDictionary<string, JsonElement>> ReadStoredValuesAsync(KernelRunReader.Run run, string prefix, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if ((await ReadStateAsync<CommittedInspection>(run, cancellationToken))?.StoredValues is not { } stored) return values;
        foreach (var (location, encoding) in stored.Where(value => value.Key.StartsWith(prefix, StringComparison.Ordinal)))
            if (await DecodeAsync(run.State.WorkflowExecutionId, location, encoding, cancellationToken) is { } value)
                values[location[prefix.Length..]] = value;
        return values;
    }

    private async ValueTask<JsonElement?> DecodeAsync(string run, string location, NativeValueEncoding stored, CancellationToken cancellationToken)
    {
        try
        {
            return await drivers.GetRequired(stored.Driver).DecodeAsync(JsonSerializer.SerializeToElement(stored.Encoding), new(run, location), cancellationToken);
        }
        // The host's own code: whatever it throws, the rest of the run's details remain available.
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    internal async ValueTask<(PersistenceMode? Mode, VariableFrameState? Variables)> ReadAsync(
        KernelRunReader.Run run, CancellationToken cancellationToken)
    {
        if (run.Header.Model != NativeExecutionModel.ModelKey) return default;

        // A published activity's Test Run holds the activity's own variables, not the workflow's.
        var executable = run.Header.TestStart?.SourceKind == IPublishedActivityTestRunReader.SourceKind ? null : run.Executable;
        if (executable is null && run.Header.Ephemeral) return default;
        if (executable is null) return (ReadMode((await ReadStateAsync<CommittedMode>(run, cancellationToken))?.Mode), null);
        if (await ReadStateAsync<CommittedInspection>(run, cancellationToken) is not { } retained) return default;
        var variables = retained.Variables is { } committed
            ? await ProjectVariablesAsync(committed, retained.StoredValues, executable, run.State.WorkflowExecutionId, cancellationToken)
            : null;
        return (ReadMode(retained.Mode), variables);
    }

    private async ValueTask<T?> ReadStateAsync<T>(KernelRunReader.Run run, CancellationToken cancellationToken) where T : class
    {
        try
        {
            var checkpoint = await (run.IsolatedReads ?? runs)
                .ReadCommittedStateAsync(new ActorRef(run.State.WorkflowExecutionId), cancellationToken);
            return checkpoint?.State is { } state ? JsonSerializer.Deserialize<T>(state) : null;
        }
        catch (JsonException)
        {
            return null;
        }
        // The rest of the instance details remain available when a checkpoint read fails transiently.
        catch (Exception error) when (error is TimeoutException or DbException { IsTransient: true })
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static PersistenceMode? ReadMode(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.Undefined => PersistenceMode.Balanced, // A readable older Native state uses the model's default.
        JsonValueKind.String => value.Value.GetString() switch
        {
            Modes.Durable => PersistenceMode.Durable,
            Modes.Balanced => PersistenceMode.Balanced,
            Modes.Ephemeral => PersistenceMode.Ephemeral,
            _ => null
        },
        _ => null
    };

    private async ValueTask<VariableFrameState> ProjectVariablesAsync(Dictionary<string, JsonNode?> variables,
        Dictionary<string, NativeValueEncoding>? storedValues, WorkflowExecutable executable, string workflowExecutionId, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, ValueEnvelope>(StringComparer.Ordinal);
        foreach (var declaration in executable.WorkflowVariables)
        {
            var name = NativeExecutableMapper.NativeVariableName(declaration.Name);
            var location = Burst.WorkflowLocation + name;
            if (storedValues?.GetValueOrDefault(location) is { } stored)
            {
                values[declaration.VariableKey] = await DecodeAsync(workflowExecutionId, location, stored, cancellationToken) is { } decoded
                    ? ValueEnvelope.Inline(declaration.Type, decoded, declaration.Policy)
                    : ValueEnvelope.External(declaration.Type, new(stored.Driver, location, ReadOnlyDictionary<string, string>.Empty), declaration.Policy);
                continue;
            }
            values[declaration.VariableKey] = !variables.TryGetValue(name, out var value)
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
    private sealed record CommittedInspection(JsonElement Mode, Dictionary<string, JsonNode?>? Variables,
        Dictionary<string, NativeValueEncoding>? StoredValues);
}
