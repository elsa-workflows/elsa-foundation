using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Foundation.Contracts;
using Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>Reads the effective mode, the workflow variables and inputs, and whether the run can have an incident from the same committed Native checkpoint.</summary>
/// <remarks>
/// A variable or input is sensitive here when a recording of the run would withhold it, whether its own declaration says so or
/// a protected value flows through it. Neither is shown when the host can no longer work that out, for example because the
/// workflow uses an activity that is not installed.
/// </remarks>
internal sealed class KernelRunInspection(KernelRuns runs, IActivityRegistry? activities = null)
{
    private static readonly RecordableValues NothingToProtect = new(new Dictionary<string, RecordableStep>(), new Dictionary<string, RecordableValue>(), new HashSet<string>());

    /// <param name="HasNoIncident">
    /// The checkpoint shows that no step of the run raised an incident, so its journal need not be read for one. False
    /// when it may have one, or when the checkpoint could not be read.
    /// </param>
    /// <param name="Inputs">The declared inputs in the order of the contract, which is by name.</param>
    internal readonly record struct Result(PersistenceMode? Mode, VariableFrameState? Variables, bool HasNoIncident,
        IReadOnlyList<KeyValuePair<string, ValueEnvelope>>? Inputs = null);

    internal async ValueTask<Result> ReadAsync(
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
                    ? new(ReadMode(metadata.Mode), null, HasNoIncident: false)
                    : default;

            if (JsonSerializer.Deserialize<CommittedInspection>(state) is not { } retained)
                return default;
            var mode = ReadMode(retained.Mode);
            var hasNoIncident = HasNoIncident(executable, checkpoint.Status, retained);
            return retained.Variables is { } committed && ReadProtection(executable) is { } protection
                ? new(mode, ProjectVariables(committed, executable, protection, run.State.WorkflowExecutionId), hasNoIncident,
                    ProjectInputs(committed, executable, protection))
                : new(mode, null, hasNoIncident);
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

    private RecordableValues? ReadProtection(WorkflowExecutable executable)
    {
        // Studio follows a run by reading it every few seconds, so map the workflow only when it has something to show.
        if (executable.WorkflowVariables.Count == 0 && executable.InputContract is not { Inputs.Count: > 0 }) return NothingToProtect;
        try
        {
            return NativeExecutableMapper.MapForRun(executable, KernelHostCapabilities.All, definition: null, activities).Recordable?.Value;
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
        RecordableValues protection, string workflowExecutionId)
    {
        var values = new Dictionary<string, ValueEnvelope>(StringComparer.Ordinal);
        foreach (var declaration in executable.WorkflowVariables)
        {
            var name = NativeExecutableMapper.NativeVariableName(declaration.Name);
            var held = variables.TryGetValue(name, out var value);
            values[declaration.VariableKey] = Project(held, value, declaration.Type, protection.Variables[name].Withheld);
        }

        return new VariableFrameState($"{workflowExecutionId}:{VariableReference.WorkflowScopeId}", VariableReference.WorkflowScopeId,
            workflowExecutionId, parentFrameId: null, VariableFrameKind.Root, values);
    }

    private static IReadOnlyList<KeyValuePair<string, ValueEnvelope>>? ProjectInputs(Dictionary<string, JsonNode?> variables, WorkflowExecutable executable,
        RecordableValues protection)
    {
        var started = variables.GetValueOrDefault(NativeExecutableMapper.InputVariable) as JsonObject;
        return executable.InputContract?.Inputs.Select(declaration =>
        {
            JsonNode? value = null;
            var held = started?.TryGetPropertyValue(declaration.Name, out value) == true;
            return KeyValuePair.Create(declaration.Name, Project(held, value, new(declaration.Type.Alias, declaration.Type.CollectionKind),
                protection.WithheldRunInputs.Contains(declaration.Name)));
        }).ToArray();
    }

    private static ValueEnvelope Project(bool held, JsonNode? value, ValueTypeDescriptor type, bool isSensitive)
    {
        var policy = new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive);
        return !held ? ValueEnvelope.Absent(type, policy)
            : value is null || value.GetValueKind() == JsonValueKind.Null ? ValueEnvelope.Null(type, policy)
            : ValueEnvelope.Inline(type, JsonSerializer.SerializeToElement(value), policy);
    }

    // Decode only the named fields. Published activity Test Runs and unheld artifacts need no variable payload.
    private sealed record CommittedMode(JsonElement Mode);
    private sealed record CommittedInspection(JsonElement Mode, Dictionary<string, JsonNode?>? Variables,
        bool InterventionEnabled, JsonElement? PendingFault);
}
