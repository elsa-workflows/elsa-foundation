using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Foundation.Contracts;
using Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>Reads the effective mode, the workflow variables and inputs, and whether the run can have an incident from the same committed Native checkpoint.</summary>
/// <remarks>
/// A variable or input is sensitive here when its own declaration says so or a protected value flows through it. Neither is
/// shown when the host can no longer work that out, for example because the workflow uses an activity that is not installed.
/// </remarks>
internal sealed class KernelRunInspection(KernelRuns runs, IRuntimeDurableValueStorageDriverRegistry drivers,
    IActivityRegistry? activities = null)
{
    private static readonly RecordableValues NothingToProtect = new(new Dictionary<string, RecordableStep>(), new Dictionary<string, RecordableValue>(),
        new HashSet<string>(), new HashSet<string>(), new HashSet<string>(), false);

    /// <param name="HasNoIncident">
    /// The checkpoint shows that no step of the run raised an incident, so its journal need not be read for one. False
    /// when it may have one, or when the checkpoint could not be read.
    /// </param>
    /// <param name="Inputs">The declared inputs in the order of the contract, which is by name.</param>
    internal readonly record struct Result(PersistenceMode? Mode, VariableFrameState? Variables, bool HasNoIncident,
        IReadOnlyList<KeyValuePair<string, ValueEnvelope>>? Inputs = null);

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

    /// <param name="fetchesStoredValues">Whether to fetch the variables and inputs that a storage driver keeps. Without it they are only referred to.</param>
    internal async ValueTask<Result> ReadAsync(KernelRunReader.Run run, bool fetchesStoredValues, CancellationToken cancellationToken)
    {
        if (run.Header.Model != NativeExecutionModel.ModelKey) return default;

        // An activity's Test Run holds the activity's own variables, not the workflow's.
        var executable = IPublishedActivityTestRunReader.IsActivitySource(run.Header.TestStart?.SourceKind) ? null : run.Executable;
        if (executable is null && run.Header.Ephemeral) return default;
        if (executable is null) return new(ReadMode((await ReadStateAsync<CommittedMode>(run, cancellationToken)).State?.Mode), null, HasNoIncident: false);
        if (await ReadStateAsync<CommittedInspection>(run, cancellationToken) is not ({ } retained, var status)) return default;

        var mode = ReadMode(retained.Mode);
        var hasNoIncident = HasNoIncident(executable, status, retained);
        // Studio follows a run by reading it every few seconds, so map the workflow only when it has something to show.
        var hasValues = executable.WorkflowVariables.Count > 0 || executable.InputContract is { Inputs.Count: > 0 };
        // A faulted Ephemeral run is saved without its values.
        if (mode == PersistenceMode.Ephemeral && status == ActorStatus.Faulted && run.Header.TestStart is null ||
            retained.Variables is not { } committed || (hasValues ? ReadProtection(executable) : NothingToProtect) is not { } protection) return new(mode, null, hasNoIncident);

        var variables = new Dictionary<string, ValueEnvelope>(StringComparer.Ordinal);
        foreach (var declaration in executable.WorkflowVariables)
        {
            var name = NativeExecutableMapper.NativeVariableName(declaration.Name);
            variables[declaration.VariableKey] = await ProjectAsync(committed, name, Burst.WorkflowLocation, declaration.Type, protection.SensitiveVariables.Contains(name));
        }

        List<KeyValuePair<string, ValueEnvelope>>? inputs = executable.InputContract is null ? null : [];
        var started = committed.GetValueOrDefault(NativeExecutableMapper.InputVariable) as JsonObject;
        foreach (var declaration in executable.InputContract?.Inputs ?? [])
            inputs!.Add(new(declaration.Name, await ProjectAsync(started, declaration.Name, Burst.InputLocation,
                new(declaration.Type.Alias, declaration.Type.CollectionKind), protection.SensitiveInputs.Contains(declaration.Name))));

        var id = run.State.WorkflowExecutionId;
        return new(mode, new($"{id}:{VariableReference.WorkflowScopeId}", VariableReference.WorkflowScopeId, id, parentFrameId: null, VariableFrameKind.Root, variables),
            hasNoIncident, inputs);

        async ValueTask<ValueEnvelope> ProjectAsync(IDictionary<string, JsonNode?>? values, string name, string at, ValueTypeDescriptor type, bool isSensitive)
        {
            var policy = new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive);
            if (retained.StoredValues?.GetValueOrDefault(at + name) is { } stored)
                return fetchesStoredValues && !isSensitive && await DecodeAsync(run.State.WorkflowExecutionId, at + name, stored, cancellationToken) is { } decoded
                    ? ValueEnvelope.Inline(type, decoded, policy)
                    : ValueEnvelope.External(type, new(stored.Driver, at + name, ReadOnlyDictionary<string, string>.Empty), policy);
            JsonNode? value = null;
            return values?.TryGetValue(name, out value) != true ? ValueEnvelope.Absent(type, policy)
                : value is null || value.GetValueKind() == JsonValueKind.Null ? ValueEnvelope.Null(type, policy)
                : ValueEnvelope.Inline(type, JsonSerializer.SerializeToElement(value), policy);
        }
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
        catch (Exception error) when (RuntimeStorageFailures.IsTransient(error))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return default;
        }
    }

    /// <summary>Which values of the workflow's runs are sensitive, or null when the host no longer has everything the workflow uses.</summary>
    internal RecordableValues? ReadProtection(WorkflowExecutable executable)
    {
        try
        {
            return NativeExecutableMapper.MapForRun(executable, KernelHostCapabilities.All with { HasStorageDriver = drivers.Contains }, definition: null, activities).Recordable?.Value;
        }
        catch (NativeMappingRefusedException)
        {
            return null;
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

    // Decode only the named fields. Published activity Test Runs and unheld artifacts need no variable payload.
    private sealed record CommittedMode(JsonElement Mode);
    private sealed record CommittedInspection(JsonElement Mode, Dictionary<string, JsonNode?>? Variables,
        Dictionary<string, NativeValueEncoding>? StoredValues, bool InterventionEnabled, JsonElement? PendingFault);
}
