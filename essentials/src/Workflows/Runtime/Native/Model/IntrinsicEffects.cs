using System.Text.Json.Nodes;

namespace Kernel.Native;

internal sealed partial class Burst
{
    /// <summary>The workflow intrinsics besides Set Variable; false for any other activity.</summary>
    private bool Intrinsic(Frame frame, ActivityBase activity)
    {
        switch (activity)
        {
            case SetOutput output:
                Output(frame, output.Name, output.Value);
                return true;
            case SetCorrelationId correlation:
                Label(frame, NativeLabels.CorrelationId, correlation.Value);
                return true;
            case SetInstanceName name:
                Label(frame, NativeLabels.InstanceName, name.Value);
                return true;
            case Kernel.Native.Finish finish:
                if (Kernel.Native.Finish.OutcomeOf(finish.Outcome) is not { } outcome)
                {
                    Fail(frame, new ActivityFault(Kernel.Native.Finish.OutcomeInvalidFaultCode,
                        $"Finish node '{frame.Node}' computed {Conversions.Text(finish.Outcome)}, which is not one outcome name. Finish ends the workflow with one outcome: return a non-empty name, or null for Done."));
                    return true;
                }
                turn.RecordFrameOutcome(NativeJournalKind.Completed, frame, [outcome]);
                turn.Record($"finish:{frame.Node}:{outcome}");
                Finish();
                return true;
            default:
                return false;
        }
    }

    // A workflow output is a field of the workflow's output object; inside a GraphActivity's body, an output of the boundary.
    private void Output(Frame frame, string name, JsonNode? value)
    {
        if (OutputRefusal(frame, name, value) is { } refused)
        {
            Fail(frame, refused);
            return;
        }
        ApplyOutput(frame, name, value);
        Complete(frame, "Done", null);
    }

    /// <summary>Why <paramref name="frame"/> may not set the output, or null; a script step's check too (spec 1264).</summary>
    private ActivityFault? OutputRefusal(Frame frame, string name, JsonNode? value)
    {
        var step = _wf.Nodes[frame.Node].Script is null ? $"Set Output '{frame.Node}'" : $"Script '{frame.Node}'";
        if (Boundary(frame) is { } boundary)
        {
            var graph = _wf.Nodes[boundary.Node].Graph!;
            if (graph.Outputs.FirstOrDefault(o => o.Name == name) is not { Value: null })
                return new ActivityFault("activity.graph.output-unassignable", $"{step} names '{name}', which GraphActivity '{boundary.Node}' does not declare as an output to assign.");
            if (_wf.Nodes[frame.Node].OutputAssignment is { } assignment)
            {
                if (value is null && !assignment.IsNullable)
                    return new ActivityFault("activity.graph.output-null", $"Activity output '{name}' does not accept null.");
                if (value is not null && options.ValidateGraphOutput?.Invoke(assignment, value) != true)
                    return new ActivityFault("activity.graph.output-invalid", $"Activity output '{name}' does not match its declared type '{assignment.TypeAlias}'.");
            }
            return null;
        }
        return _s.Variables.GetValueOrDefault("output") is null or JsonObject
            ? null
            : new ActivityFault("workflow.output.conflict", $"{step} names a field of the workflow's output, which holds a value that is not an object.");
    }

    /// <summary>Sets an output <see cref="OutputRefusal"/> admitted.</summary>
    private void ApplyOutput(Frame frame, string name, JsonNode? value)
    {
        if (Boundary(frame) is { } boundary)
        {
            var state = Values.To<GraphState>(boundary.State)!;
            var assigned = new Dictionary<string, JsonNode?>(state.Assigned ?? [], StringComparer.Ordinal) { [name] = value?.DeepClone() };
            boundary.State = Values.From(state with { Assigned = assigned });
            return;
        }
        var fields = (JsonObject?)_s.Variables.GetValueOrDefault("output") ?? new JsonObject();
        fields[name] = value?.DeepClone();
        _s.Variables["output"] = fields;
        frame.CommittedWorkflowState |= NativeWorkflowStateChanges.Outputs;
    }

    private void Label(Frame frame, string label, JsonNode? value)
    {
        string? text = null;
        if (value is not null && !(value is JsonValue scalar && scalar.GetValueKind() == System.Text.Json.JsonValueKind.String && scalar.TryGetValue(out text)))
        {
            Fail(frame, new ActivityFault("workflow.label.invalid", $"'{frame.Node}' sets {label} to a value that is not a string."));
            return;
        }
        if (ApplyLabel(label, text) is { } refused)
        {
            Fail(frame, refused);
            return;
        }
        frame.CommittedWorkflowState |= label == NativeLabels.CorrelationId
            ? NativeWorkflowStateChanges.CorrelationId
            : NativeWorkflowStateChanges.InstanceName;
        Complete(frame, "Done", null);
    }

    /// <summary>
    /// Why a script step may not set the label, checked before anything of the step is written (spec 1264): the actor's
    /// size limit, which Set Correlation Id and Set Instance Name meet when they set it.
    /// </summary>
    private static ActivityFault? LabelRefusal(Frame frame, string label, string? value) =>
        !string.IsNullOrWhiteSpace(value) && System.Text.Encoding.UTF8.GetByteCount(value) > NativeLabels.MaxValueBytes
            ? new ActivityFault("workflow.label.refused", $"'{frame.Node}' sets {label} to a value longer than {NativeLabels.MaxValueBytes:N0} UTF-8 bytes.")
            : null;

    /// <summary>Sets a label; a blank value clears it, as the old core reads a blank correlation id or name as none.</summary>
    private ActivityFault? ApplyLabel(string label, string? text)
    {
        var normalized = NormalizeLabel(text);
        try { turn.SetLabel(label, normalized); }
        catch (Exception refused) when (refused is ArgumentException or NotSupportedException)
        {
            return new ActivityFault("workflow.label.refused", refused.Message);
        }
        if (label == NativeLabels.CorrelationId) _s.CorrelationId = normalized;
        if (label == NativeLabels.InstanceName) _s.InstanceName = normalized;
        return null;
    }

    private ActivityFault? ApplyLabelPair(string? correlationId, string? instanceName)
    {
        correlationId = NormalizeLabel(correlationId);
        instanceName = NormalizeLabel(instanceName);
        try
        {
            if (!turn.TrySetCorrelationAndInstanceName(correlationId, instanceName))
                return new ActivityFault("workflow.label.refused", "This host cannot set the correlation ID and instance name atomically in one activity.");
        }
        catch (Exception refused) when (refused is ArgumentException or NotSupportedException)
        {
            return new ActivityFault("workflow.label.refused", refused.Message);
        }
        _s.CorrelationId = correlationId;
        _s.InstanceName = instanceName;
        return null;
    }

    private static string? NormalizeLabel(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    /// <summary>The nearest GraphActivity whose body this frame is in.</summary>
    private Frame? Boundary(Frame frame)
    {
        for (var parent = ParentOf(frame); parent is not null; parent = ParentOf(parent))
            if (_wf.Nodes[parent.Node].Type == typeof(GraphActivity)) return parent;
        return null;
    }
}
