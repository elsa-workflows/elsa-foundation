using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>
/// The current values of a kernel run's workflow variables (spec 1266): the values its last commit holds, read from the
/// committed Native state and keyed by the published declarations. The engine keeps them by Native name
/// (<see cref="NativeExecutableMapper.NativeVariableName"/>); the frame keys them by variable key, as the runtime's root
/// frame does. Values are not redacted here: a caller applies its reader's rule.
/// </summary>
internal sealed class KernelRunVariables(KernelRuns runs)
{
    /// <summary>The run's root variable frame, or null for a run that is not a Native run, a published activity's Test Run,
    /// a run whose state or executable cannot be read, or a read that timed out or failed transiently.</summary>
    internal async ValueTask<VariableFrameState?> ReadAsync(KernelRunReader.Run run, CancellationToken cancellationToken)
    {
        // Only the Native model keeps its variables in this shape. A published activity's Test Run runs the activity's
        // body as its root: its variables are the activity's own, not workflow variables, as its outputs are not the run's.
        if (run.Executable is not { } executable || run.Header.Model != Kernel.Native.NativeExecutionModel.ModelKey ||
            run.Header.TestStart?.SourceKind == IPublishedActivityTestRunReader.SourceKind) return null;
        CommittedActorCheckpoint? checkpoint;
        // A read the store could not answer now (a held lock, a transient fault) leaves the details without variables
        // rather than failing them: the rest of the run's details were already read.
        try { checkpoint = await (run.IsolatedReads ?? runs).ReadCommittedStateAsync(new ActorRef(run.State.WorkflowExecutionId), cancellationToken); }
        catch (Exception error) when (error is TimeoutException or DbException { IsTransient: true })
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        return checkpoint?.State is { } state ? Project(state, executable, run.State.WorkflowExecutionId) : null;
    }

    /// <summary>The root frame of the declared workflow variables in this committed Native state; null for a state that holds none.</summary>
    internal static VariableFrameState? Project(string state, WorkflowExecutable executable, string workflowExecutionId)
    {
        Dictionary<string, JsonNode?>? variables;
        try { variables = JsonSerializer.Deserialize<CommittedVariables>(state)?.Variables; }
        catch (JsonException) { return null; }
        if (variables is null) return null;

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

    // Only the variables of the committed Native state; the rest of it is skipped unread.
    private sealed record CommittedVariables(Dictionary<string, JsonNode?>? Variables);
}
