using System.Text.Json.Nodes;

namespace Kernel.Native;

/// <summary>
/// The workflow state one script step reads and writes (#6792, spec 1264; ADR 0090, kept by ADR 0099). A read reaches the
/// engine's own read of the Native variable that serves the name, which records it for the lost-update rule, or what this
/// step already wrote. Every write is kept here and applied by <see cref="Burst.Complete"/> in the step's own commit, before
/// its captures; a step that faults or is cancelled drops it unapplied.
/// </summary>
/// <remarks>Interim piece of ADR 0101 slice 3 (#6779).</remarks>
internal sealed class ScriptStepState : INativeStepState
{
    private readonly Burst _burst;
    private readonly Frame _frame;
    private readonly ScriptAccess _access;
    private readonly Dictionary<string, HostVariableRead> _variables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Variable, JsonNode? Value)> _writes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonNode?> _outputs = new(StringComparer.Ordinal);
    private (bool Set, string? Value) _correlationId, _instanceName;

    public ScriptStepState(Burst burst, Frame frame, ScriptAccess access)
    {
        (_burst, _frame, _access) = (burst, frame, access);
        // Variables come nearest scope first, so the first of a name is the one a script reads and writes.
        foreach (var variable in access.Variables) _variables.TryAdd(variable.Name, variable);
        VariableNames = [.. _variables.Keys];
    }

    public IReadOnlyList<string> VariableNames { get; }

    internal bool HasWorkflowStateAccess => _access.WorkflowState;

    /// <summary>The first read this host refused, naming the variable and never a value; null when none was.</summary>
    public string? Refusal { get; private set; }

    /// <summary>The variable writes, by Native variable, in the order the script first wrote each.</summary>
    internal IEnumerable<(string Variable, JsonNode? Value)> Writes => _writes.Values;

    internal IReadOnlyDictionary<string, JsonNode?> Outputs => _outputs;

    internal (bool Set, string? Value) CorrelationIdWrite => _correlationId;

    internal (bool Set, string? Value) InstanceNameWrite => _instanceName;

    public NativeVariableRead ReadVariable(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_writes.TryGetValue(name, out var written)) return NativeVariableRead.Present(written.Value?.DeepClone());
        if (!_variables.TryGetValue(name, out var candidate)) return NativeVariableRead.Missing;
        if (candidate.Variable is not { } variable)
        {
            var refusal = $"The script read variable '{name}', which this host refuses. {candidate.Refusal ?? "This host does not map the variable."}";
            Refusal ??= refusal;
            return NativeVariableRead.Refused(refusal);
        }
        return NativeVariableRead.Present(_burst.Read(_frame, variable)?.DeepClone());
    }

    public bool IsReadOnly(string name) => _access.ReadOnly.Contains(name, StringComparer.Ordinal) ||
        _access.WriteTargets is { } targets && _variables.TryGetValue(name, out var candidate) &&
        candidate.Variable is { } variable && !targets.Contains(variable);

    public void WriteVariable(string name, JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!_variables.TryGetValue(name, out var candidate))
            throw new NativeScriptCompletionException(INativeStepState.RefusedCode,
                $"The script wrote variable '{name}', which is not a variable this step can see. Declare the variable, or write another one.");
        if (candidate.Variable is not { } variable)
            throw new NativeScriptCompletionException(INativeStepState.RefusedCode,
                $"The script wrote variable '{name}', which this host refuses. {candidate.Refusal ?? "This host does not map the variable."}");
        if (IsReadOnly(name))
            throw new NativeScriptCompletionException(INativeStepState.RefusedCode, $"The script wrote variable '{name}', which is read-only to it.");
        _writes[name] = (variable, value?.DeepClone());
    }

    public bool TryGetOutput(string name, out JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        RequireWorkflowState();
        if (_outputs.TryGetValue(name, out var set))
        {
            value = set?.DeepClone();
            return true;
        }
        return _burst.TryGetOutput(_frame, name, out value);
    }

    public void SetOutput(string name, JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        RequireWorkflowState();
        _outputs[name] = value?.DeepClone();
    }

    public string? CorrelationId
    {
        get
        {
            RequireWorkflowState();
            return _correlationId.Set ? _correlationId.Value : _burst.CorrelationId;
        }
        set
        {
            RequireWorkflowState();
            _correlationId = (true, value);
        }
    }

    /// <summary>The instance name, including this step's pending assignment.</summary>
    public string? InstanceName
    {
        get
        {
            RequireWorkflowState();
            return _instanceName.Set ? _instanceName.Value : _burst.InstanceName;
        }
        set
        {
            RequireWorkflowState();
            _instanceName = (true, value);
        }
    }

    private void RequireWorkflowState()
    {
        if (!_access.WorkflowState)
            throw new NativeScriptCompletionException(INativeStepState.RefusedCode, "This script's node does not declare workflow state access.");
    }
}

internal sealed partial class Burst
{
    private Dictionary<string, ScriptStepState>? _stepStates;

    /// <summary>The correlation id the instance has now.</summary>
    internal string? CorrelationId => _s.CorrelationId;
    // The actor label already held the name before model checkpoints recorded it. A known missing label is a clear.
    internal string? InstanceName => turn.TryReadInstanceName(out var value) ? value : _s.InstanceName;

    /// <summary>A new step state for a script node's frame (spec 1264); null for any other node.</summary>
    private ScriptStepState? StepStateFor(Frame frame)
    {
        var node = _wf.Nodes[frame.Node];
        var access = node.Script;
        if (node.Hosted?.AccessesWorkflowState == true)
        {
            if (_s.Mode == Modes.Ephemeral || node.Background || Boundary(frame) is not null) return null;
            access = access is null ? new([], [], WorkflowState: true) : access with { WorkflowState = true };
        }
        if (access is null) return null;
        var state = new ScriptStepState(this, frame, access);
        (_stepStates ??= new(StringComparer.Ordinal))[frame.Id] = state;
        return state;
    }

    /// <summary>Takes a frame's step state, which is then applied or dropped; null where it has none.</summary>
    private ScriptStepState? TakeStepState(Frame frame) =>
        _stepStates is not null && _stepStates.Remove(frame.Id, out var state) ? state : null;

    /// <summary>A committed workflow output; inside a GraphActivity's body, the boundary's output.</summary>
    internal bool TryGetOutput(Frame frame, string name, out JsonNode? value)
    {
        value = null;
        if (Boundary(frame) is { } boundary)
        {
            if (Values.To<GraphState>(boundary.State)?.Assigned is not { } assigned || !assigned.TryGetValue(name, out var set)) return false;
            value = set?.DeepClone();
            return true;
        }
        if (_s.Variables.GetValueOrDefault("output") is not JsonObject fields || !fields.TryGetPropertyValue(name, out var field)) return false;
        value = field?.DeepClone();
        return true;
    }

    /// <summary>
    /// Checks a script step's writes before anything is written (spec 1264): each output as Set Output checks it, each label
    /// as Set Correlation Id and Set Instance Name check it, each variable's null contract. Returns the writes to apply, or
    /// null when the step faulted.
    /// </summary>
    private List<(string Variable, JsonNode? Value)>? CheckScriptWrites(Frame frame, ScriptStepState state)
    {
        foreach (var (name, value) in state.Outputs)
            if (OutputRefusal(frame, name, value) is { } refused) { Fail(frame, refused); return null; }
        foreach (var (label, (set, value)) in ScriptLabels(state))
            if (set && LabelRefusal(frame, label, value) is { } refused) { Fail(frame, refused); return null; }
        var writes = new List<(string Variable, JsonNode? Value)>();
        foreach (var (variable, value) in state.Writes)
        {
            if (!Admits(frame, variable, value, out var written)) return null;
            writes.Add((variable, written));
        }
        return writes;
    }

    /// <summary>Applies a checked script step's outputs and labels; its variable writes are applied with the captures.</summary>
    private bool ApplyScriptState(Frame frame, ScriptStepState state)
    {
        var (setCorrelation, correlation) = state.CorrelationIdWrite;
        var (setName, instanceName) = state.InstanceNameWrite;
        var refusal = (setCorrelation, setName) switch
        {
            (true, true) => ApplyLabelPair(correlation, instanceName),
            (true, false) => ApplyLabel(NativeLabels.CorrelationId, correlation),
            (false, true) => ApplyLabel(NativeLabels.InstanceName, instanceName),
            _ => null
        };
        if (refusal is not null)
        {
            Fail(frame, refusal);
            return false;
        }
        foreach (var (name, value) in state.Outputs) ApplyOutput(frame, name, value);
        if (setCorrelation) frame.CommittedWorkflowState |= NativeWorkflowStateChanges.CorrelationId;
        if (setName) frame.CommittedWorkflowState |= NativeWorkflowStateChanges.InstanceName;
        return true;
    }

    private static IEnumerable<(string Label, (bool Set, string? Value) Write)> ScriptLabels(ScriptStepState state) =>
        [(NativeLabels.CorrelationId, state.CorrelationIdWrite), (NativeLabels.InstanceName, state.InstanceNameWrite)];
}
