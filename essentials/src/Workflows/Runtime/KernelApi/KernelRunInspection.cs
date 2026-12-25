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

/// <summary>Reads the effective mode, the workflow variables and whether the run can have an incident from the same committed Native checkpoint.</summary>
internal sealed class KernelRunInspection(KernelRuns runs, IRuntimeDurableValueStorageDriverRegistry drivers)
{
    /// <param name="HasNoIncident">
    /// The checkpoint shows that no step of the run raised an incident, so its journal need not be read for one. False
    /// when it may have one, or when the checkpoint could not be read.
    /// </param>
    internal readonly record struct Result(PersistenceMode? Mode, VariableFrameState? Variables, bool HasNoIncident);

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
        if ((await ReadStateAsync<CommittedInspection>(run, cancellationToken)).State?.StoredValues is not { } stored) return values;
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

    /// <param name="fetchesStoredValues">Whether to fetch the variables that a storage driver keeps. Without it they are only referred to.</param>
    internal async ValueTask<Result> ReadAsync(KernelRunReader.Run run, bool fetchesStoredValues, CancellationToken cancellationToken)
    {
        if (run.Header.Model != NativeExecutionModel.ModelKey) return default;

        // A published activity's Test Run holds the activity's own variables, not the workflow's.
        var executable = run.Header.TestStart?.SourceKind == IPublishedActivityTestRunReader.SourceKind ? null : run.Executable;
        if (executable is null && run.Header.Ephemeral) return default;
        if (executable is null) return new(ReadMode((await ReadStateAsync<CommittedMode>(run, cancellationToken)).State?.Mode), null, HasNoIncident: false);
        if (await ReadStateAsync<CommittedInspection>(run, cancellationToken) is not ({ } retained, var status)) return default;
        var variables = retained.Variables is { } committed
            ? await ProjectVariablesAsync(committed, retained.StoredValues, fetchesStoredValues, executable, run.State.WorkflowExecutionId, cancellationToken)
            : null;
        return new(ReadMode(retained.Mode), variables, HasNoIncident(executable, status, retained));
    }

    private async ValueTask<(T? State, ActorStatus Status)> ReadStateAsync<T>(KernelRunReader.Run run, CancellationToken cancellationToken) where T : class
    {
        try
        {
            var checkpoint = await (run.IsolatedReads ?? runs)
                .ReadCommittedStateAsync(new ActorRef(run.State.WorkflowExecutionId), cancellationToken);
            return checkpoint?.State is { } state ? (JsonSerializer.Deserialize<T>(state), checkpoint.Status) : default;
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

    // Under Fault the first incident's fault stays in the state until it ends the run, faulted. A step an operator can retry
    // leaves an incident on a run that goes on, and so does ContinueWithIncidents.
    private static bool HasNoIncident(WorkflowExecutable executable, ActorStatus status, CommittedInspection state) =>
        status is ActorStatus.Running or ActorStatus.Finished &&
        executable.IncidentStrategy.Equals(IncidentStrategyBuiltIns.FaultReference) &&
        state is { InterventionEnabled: false, PendingFault: null };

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
        Dictionary<string, NativeValueEncoding>? storedValues, bool fetchesStoredValues, WorkflowExecutable executable, string workflowExecutionId,
        CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, ValueEnvelope>(StringComparer.Ordinal);
        foreach (var declaration in executable.WorkflowVariables)
        {
            var name = NativeExecutableMapper.NativeVariableName(declaration.Name);
            var location = Burst.WorkflowLocation + name;
            if (storedValues?.GetValueOrDefault(location) is { } stored)
            {
                values[declaration.VariableKey] = fetchesStoredValues && await DecodeAsync(workflowExecutionId, location, stored, cancellationToken) is { } decoded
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
        Dictionary<string, NativeValueEncoding>? StoredValues, bool InterventionEnabled, JsonElement? PendingFault);
}
