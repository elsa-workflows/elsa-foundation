using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Kernel.Native;

// The ported activities. Semantics follow the Elsa 4 sources the activity map names; what differs is in NATIVE.md.

// ---- composites ------------------------------------------------------------------------------------------------------

/// <summary>A composite that a graph Complete in its body can end (<see cref="ExitEffect"/>).</summary>
internal interface IExitBoundary
{
    void OnExit(CompositeContext context, ExitEffect exit);
}

/// <summary>A GraphActivity's frame: its body's scope, and the outputs a Set Output in its body assigned.</summary>
public sealed record GraphState(string Scope)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, JsonNode?>? Assigned { get; init; }
}

/// <summary>
/// The old core's GraphActivity, a placed reusable activity: its body (its one child) runs in a scope that declares its
/// inputs and, within that, its local variables, and sees nothing outside it, as the old core's closed graph scope: a read
/// of an undeclared name is null and a write of one stays in the body's variables. Its input bindings are read where it is placed. It completes with an outcome its mappings give the body's outcome, or
/// with the one a Complete in its body names, which ends the rest of the body. Its result is its outputs, read in that
/// scope as it completes. A nested GraphActivity is its own boundary.
/// </summary>
public sealed class GraphActivity : CompositeActivity, IExitBoundary
{
    public const string CompleteOutcomeUnknownFaultCode = "activity.graph.complete.outcome-unknown";
    public const string EntryCompletedWithoutMappingFaultCode = "activity.graph.entry-completed-without-mapping";
    public const string OutcomeUnmappedFaultCode = "activity.graph.outcome-unmapped";
    public const string InputRequiredFaultCode = "activity.graph.input-required";
    public const string CompleteOutsideFaultCode = "activity.graph.complete.outside";
    public const string OutputRequiredFaultCode = "activity.graph.output-required";

    protected internal override void Execute(CompositeContext context)
    {
        var graph = context.Node.Graph!;
        var inputs = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var input in graph.Inputs)
        {
            // A bound input is supplied, also when it evaluates to null, as the old core tells a supplied null from absence.
            if (context.Node.Inputs.TryGetValue(input.Name, out var binding)) inputs[input.Name] = context.Evaluate(binding);
            else if (input.Default is { } fallback) inputs[input.Name] = context.EvaluateOver(fallback, inputs);     // sees the inputs given so far, nothing outside
            else if (input.Required)
            {
                context.Fault(new ActivityFault(InputRequiredFaultCode, $"Required input '{input.Name}' of GraphActivity '{context.Node.Id}' has no value."));
                return;
            }
            else inputs[input.Name] = null;
        }
        var inputScope = context.CreateLexicalScope(inputs);
        var variables = graph.Variables.ToDictionary(v => v.Name, v => v.Value is { } value ? context.EvaluateInScope(value, inputScope, closed: true) : null, StringComparer.Ordinal);
        var scope = context.CreateLexicalScope(variables, inputScope);
        context.SetState(new GraphState(scope));
        context.ScheduleInScope(context.Children[0], scope);
    }

    protected internal override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        var graph = context.Node.Graph!;
        // A body that faulted under ContinueWithIncidents ended with no outcome; the boundary selects none either.
        if (child.Faulted)
        {
            Finish(context, []);
            return;
        }
        if (graph.OutcomeMappings.Count == 0)
        {
            // When every outcome comes from a Complete, a body that ends without reaching one has chosen none.
            if (graph.CompleteOutcomes.Count != 0)
                context.Fault(new ActivityFault(EntryCompletedWithoutMappingFaultCode, $"The body of GraphActivity '{context.Node.Id}' ended without reaching a Complete, and no outcome mapping covers it."));
            else Finish(context, ["Done"]);
            return;
        }
        // The body may select several outcomes, or none (spec 1208): each selected one maps to its boundary outcome, in
        // order, and the boundary selects them all; with none, it selects none.
        var outcomes = new List<string>();
        foreach (var selected in child.Selection)
        {
            if (!graph.OutcomeMappings.TryGetValue(selected, out var outcome))
            {
                context.Fault(new ActivityFault(OutcomeUnmappedFaultCode, $"The body of GraphActivity '{context.Node.Id}' ended on '{selected}', which no outcome mapping covers."));
                return;
            }
            if (!outcomes.Contains(outcome, StringComparer.Ordinal)) outcomes.Add(outcome);
        }
        Finish(context, outcomes);
    }

    // A Complete names its outcomes by reference key; a computed one (spec 1248) may name one by its name instead, exactly.
    // The boundary passes every one to its parent (spec 1208 FR-032).
    void IExitBoundary.OnExit(CompositeContext context, ExitEffect exit)
    {
        var declared = context.Node.Graph!.CompleteOutcomes;
        var outcomes = new List<string>();
        foreach (var key in exit.Outcomes)
        {
            var outcome = declared.TryGetValue(key, out var byKey) ? byKey
                : exit.Computed is not null && declared.Values.Contains(key, StringComparer.Ordinal) ? key
                : null;
            if (outcome is null)
            {
                context.Fault(new ActivityFault(CompleteOutcomeUnknownFaultCode, exit.Computed is { } computed
                    ? $"Complete node {computed.Complete} computed {computed.Value}, which names '{key}', an outcome graph activity '{context.Node.Id}' does not declare. It declares {string.Join(", ", declared.Select(pair => pair.Key == pair.Value ? $"'{pair.Key}'" : $"'{pair.Value}' ('{pair.Key}')"))}."
                    : $"A Complete names outcome '{key}', which GraphActivity '{context.Node.Id}' does not declare."));
                return;
            }
            if (!outcomes.Contains(outcome, StringComparer.Ordinal)) outcomes.Add(outcome);
        }
        Finish(context, outcomes);
    }

    // Completing ends whatever of the body still runs, then releases its scopes.
    private static void Finish(CompositeContext context, IReadOnlyList<string> outcomes)
    {
        var graph = context.Node.Graph!;
        JsonObject? outputs = null;
        if (graph.Outputs.Count != 0)
        {
            var state = context.ReadState<GraphState>()!;
            outputs = [];
            // An output is its mapping read in the boundary's scope, or what a Set Output in the body assigned it.
            foreach (var output in graph.Outputs)
            {
                if (output.Value is { } mapping) outputs[output.Name] = context.EvaluateInScope(mapping, state.Scope, closed: true);
                else if (state.Assigned?.TryGetValue(output.Name, out var assigned) == true) outputs[output.Name] = assigned?.DeepClone();
                else if (output.Required)
                {
                    context.Fault(new ActivityFault(OutputRequiredFaultCode, $"Required output '{output.Name}' of GraphActivity '{context.Node.Id}' was neither assigned nor mapped."));
                    return;
                }
            }
        }
        context.Complete(outcomes, outputs);
    }

    /// <summary>The definition's own rules, checked when it is registered.</summary>
    internal static void Validate(Node node, string workflow)
    {
        if (node.Graph is not { } graph) throw new InvalidOperationException($"GraphActivity '{node.Id}' in '{workflow}' declares no boundary.");
        if (node.Children.Count != 1) throw new InvalidOperationException($"GraphActivity '{node.Id}' in '{workflow}' needs exactly one body.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in graph.Inputs.Select(i => i.Name).Concat(graph.Variables.Select(v => v.Name)))
            if (string.IsNullOrEmpty(name) || !names.Add(name))
                throw new InvalidOperationException($"GraphActivity '{node.Id}' in '{workflow}' needs unique, non-empty input and variable names ('{name}').");
        if (graph.Outputs.Select(o => o.Name).Distinct(StringComparer.Ordinal).Count() != graph.Outputs.Count || graph.Outputs.Any(o => string.IsNullOrEmpty(o.Name)))
            throw new InvalidOperationException($"GraphActivity '{node.Id}' in '{workflow}' needs unique, non-empty output names.");
        // Inputs are bound by name without case, so two inputs may not differ by case alone.
        if (graph.Inputs.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != graph.Inputs.Count)
            throw new InvalidOperationException($"GraphActivity '{node.Id}' in '{workflow}' declares inputs whose names differ only by case.");
        if (graph.OutcomeMappings.Concat(graph.CompleteOutcomes).Any(p => string.IsNullOrWhiteSpace(p.Key) || string.IsNullOrWhiteSpace(p.Value)))
            throw new InvalidOperationException($"GraphActivity '{node.Id}' in '{workflow}' maps from a blank outcome or key, or to an empty outcome.");
        // An input bound under a name the boundary does not declare is a mistake, as the old core refuses unknown input keys.
        if (node.Inputs.Keys.FirstOrDefault(key => !graph.Inputs.Any(i => string.Equals(i.Name, key, StringComparison.OrdinalIgnoreCase))) is { } unknown)
            throw new InvalidOperationException($"GraphActivity '{node.Id}' in '{workflow}' binds '{unknown}', which it does not declare as an input.");
    }

    /// <summary>A Set Output names a literal output; inside a GraphActivity's body, one the boundary declares and maps no binding to.</summary>
    internal static void ValidateOutput(Node setOutput, Node? boundary, string workflow)
    {
        if (!(setOutput.Inputs.GetValueOrDefault("Name") is LiteralBinding { Value: JsonValue literal } && literal.TryGetValue<string>(out var name) && !string.IsNullOrWhiteSpace(name)))
            throw new InvalidOperationException($"Set Output '{setOutput.Id}' in '{workflow}' needs a literal, non-blank output name.");
        if (boundary is not null && boundary.Graph?.Outputs.FirstOrDefault(o => o.Name == name) is not { Value: null })
            throw new InvalidOperationException($"Set Output '{setOutput.Id}' in '{workflow}' names '{name}', which GraphActivity '{boundary.Id}' does not declare as an output to assign.");
    }

    /// <summary>A Complete needs an enclosing GraphActivity, and each literal outcome must be one that boundary declares.</summary>
    internal static void ValidateExit(Node complete, Node? boundary, string workflow)
    {
        if (boundary is null) throw new InvalidOperationException($"Complete '{complete.Id}' in '{workflow}' has no enclosing GraphActivity.");
        if (complete.Captures.Count != 0) throw new InvalidOperationException($"Complete '{complete.Id}' in '{workflow}' has no result to capture.");
        if (complete.Inputs.GetValueOrDefault("Outcome") is LiteralBinding { Value: JsonValue literal } && literal.TryGetValue<string>(out var key) &&
            !string.IsNullOrWhiteSpace(key) && boundary.Graph?.CompleteOutcomes.ContainsKey(key) != true)
            throw new InvalidOperationException($"Complete '{complete.Id}' in '{workflow}' names outcome '{key}', which GraphActivity '{boundary.Id}' does not declare.");
        if (complete.Inputs.GetValueOrDefault("Outcomes") is LiteralBinding { Value: JsonArray listed })
            foreach (var item in listed)
                if (item is JsonValue entry && entry.TryGetValue<string>(out var listedKey) && !string.IsNullOrWhiteSpace(listedKey) &&
                    boundary.Graph?.CompleteOutcomes.ContainsKey(listedKey) != true)
                    throw new InvalidOperationException($"Complete '{complete.Id}' in '{workflow}' names outcome '{listedKey}', which GraphActivity '{boundary.Id}' does not declare.");
    }
}

// ---- waiting ---------------------------------------------------------------------------------------------------------

/// <summary>
/// A Dispatch Workflow's result, in the shape the designer's activity declares (spec 1245 FR-001 to FR-004a).
/// </summary>
/// <param name="Output">
/// The child's outputs by name after a child that completed, and an empty object after one that faulted or was
/// cancelled. Absent without a wait: a capture of it then writes nothing.
/// </param>
/// <param name="Status">Dispatched, Completed, Faulted or Cancelled: the outcome's name.</param>
/// <param name="ChildWorkflowExecutionId">The run the Dispatch Workflow started.</param>
public sealed record DispatchResult(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonNode? Output,
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChildWorkflowExecutionId = null)
{
    /// <summary>
    /// What a faulted child ended with (its fault's code and message). The designer's activity has no such output, so
    /// no published workflow reads it; a workflow authored for the Native model can.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonNode? Fault { get; init; }

    internal const string Dispatched = "Dispatched";
    internal const string Completed = "Completed";
}

public sealed record DispatchState(string Workflow);

public sealed record ChildDone(string Status, JsonNode? Output, string Child);

/// <summary>
/// Elsa 4 read the parent's state, executable and node pin from stores and staged a dispatch record. Here: without a
/// wait, a detached start effect; with a wait, a child trigger (the kernel's Start) and its child-finished message.
/// </summary>
public sealed class DispatchWorkflow : StatefulActivity<DispatchResult, DispatchState, ChildDone>
{
    internal const string InvalidInputFaultCode = "dispatch.input.invalid";

    [Input] public string Workflow { get; set; } = "";
    [Input] public JsonObject? Input { get; set; }
    [Input] public bool WaitForCompletion { get; set; }

    /// <summary>The child's correlation id. Unbound or blank, the child gets the parent's, as the designer's activity gives it.</summary>
    [Input] public JsonNode? CorrelationId { get; set; }
    [Input] public string Mode { get; set; } = Modes.Balanced;

    protected override ValueTask<Transition> ExecuteAsync(StartContext<ChildDone> context)
    {
        if (!TryReadCorrelationId(CorrelationId, out var correlationId))
            return new(Fault(InvalidInputFaultCode,
                $"The correlation id is not text of at most {NativeLabels.MaxValueBytes:N0} UTF-8 bytes."));
        return new(WaitForCompletion
            // A waited child is the parent's own: cancelling the parent, or this activity, cancels it. Without a wait
            // the child is detached and nothing cancels it with its parent.
            ? Suspend(new DispatchState(Workflow), new ChildTrigger(Workflow, Input, Mode) { CorrelationId = correlationId })
            // The model adds the child's id when the effect starts it.
            : Complete(new DispatchResult(null, DispatchResult.Dispatched), DispatchResult.Dispatched).With(new DispatchEffect(Workflow, Input, Mode) { CorrelationId = correlationId }));
    }

    protected override ValueTask<Transition> ResumeAsync(ResumeContext<DispatchState, ChildDone> context)
    {
        // The outcome names the status. Only a child that completed has outputs to carry; any other end reads as none.
        var status = context.Trigger.Status switch { "Finished" => DispatchResult.Completed, var other => other };
        // A published child's output is an object; a Native-authored child may set any value, which passes as it is.
        var output = status == DispatchResult.Completed && context.Trigger.Output is { } outputs ? outputs : new JsonObject();
        var fault = status == "Faulted" ? context.Trigger.Output : null;
        return new(Complete(new DispatchResult(output, status, context.Trigger.Child) { Fault = fault }, status));
    }

    // Null for an unbound or blank id, which leaves the child with the parent's.
    private static bool TryReadCorrelationId(JsonNode? value, out string? correlationId)
    {
        correlationId = null;
        if (value is null) return true;
        if (value is not JsonValue scalar || scalar.GetValueKind() != System.Text.Json.JsonValueKind.String || !scalar.TryGetValue<string>(out var text))
            return false;
        if (string.IsNullOrWhiteSpace(text)) return true;
        correlationId = text.Trim();
        return System.Text.Encoding.UTF8.GetByteCount(correlationId) <= NativeLabels.MaxValueBytes;
    }
}
