using System.Text.Json.Nodes;

namespace Kernel.Native;

/// <summary>
/// The old core's graph Complete: ends the nearest enclosing GraphActivity with the boundary outcomes it names, from any
/// depth in its body. It is unrelated to Break. It names them in one of three ways, exclusively:
/// <list type="bullet">
/// <item><see cref="Outcome"/>: one reference key the boundary declares;</item>
/// <item><see cref="Outcomes"/>: several literal reference keys, which the boundary all passes on (spec 1208 FR-032);</item>
/// <item><see cref="ComputedOutcome"/>, when <see cref="Computed"/>: an expression's value (spec 1248): null for done, an outcome's
/// reference key or name, or a non-empty list of them. Any other value faults this node
/// (<see cref="ComputedOutcomeInvalidFaultCode"/>); a name the boundary does not declare faults the boundary.</item>
/// </list>
/// </summary>
public sealed class Complete : Activity, IPrototypeCompositeDefinition, IPrototypeBoundaryExit
{
    IReadOnlyDictionary<string, string> IPrototypeCompositeDefinition.BoundInputMarkers =>
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [nameof(ComputedOutcome)] = nameof(Computed) };

    void IPrototypeCompositeDefinition.Map(PrototypeCompositeDefinition context) { }

    public const string OutcomeRequiredFaultCode = "activity.graph.complete.outcome-required";
    public const string OutcomeConflictFaultCode = "activity.graph.complete.outcome-conflict";
    public const string ComputedOutcomeInvalidFaultCode = "activity.graph.complete.computed-outcome-invalid";

    /// <summary>The natural outcome's reference key, which a null computed outcome completes with.</summary>
    public const string DoneReferenceKey = "done";

    [Input] public string? Outcome { get; set; }

    /// <summary>Several reference keys, a list of strings.</summary>
    [Input] public JsonNode? Outcomes { get; set; }

    /// <summary>The computed outcome's value; read only when <see cref="Computed"/>.</summary>
    [Input] public JsonNode? ComputedOutcome { get; set; }

    /// <summary>Whether <see cref="ComputedOutcome"/> is bound: the host sets it where it maps a bound computed outcome.</summary>
    [Input] public bool Computed { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context)
    {
        if (Outcomes is not (null or JsonArray))
            return new(Fault(OutcomeRequiredFaultCode, $"Complete node '{context.NodeId}' reads {Outcomes.ToJsonString()} for 'outcomes', which is not a list of boundary outcomes."));
        var listed = Outcomes as JsonArray;
        var hasListed = listed is { Count: > 0 };
        if (Computed)
        {
            if (!string.IsNullOrWhiteSpace(Outcome) || hasListed)
                return new(Fault(OutcomeConflictFaultCode, $"Complete node '{context.NodeId}' sets both 'computedOutcome' and a literal outcome."));
            var names = ComputedOutcome switch
            {
                null => [DoneReferenceKey],
                JsonValue value when value.GetValueKind() == System.Text.Json.JsonValueKind.String && value.GetValue<string>() is { Length: > 0 } name => [name],
                JsonArray { Count: > 0 } list when list.All(item => item is JsonValue entry && entry.GetValueKind() == System.Text.Json.JsonValueKind.String && entry.GetValue<string>().Length > 0) =>
                    list.Select(item => item!.GetValue<string>()).Distinct(StringComparer.Ordinal).ToArray(),
                _ => (string[]?)null
            };
            if (names is null)
                return new(Fault(ComputedOutcomeInvalidFaultCode,
                    $"Complete node '{context.NodeId}' computed {ComputedOutcome!.ToJsonString()}, which is not an outcome: it must be an outcome name, a non-empty list of outcome names, or null for done."));
            return new(Complete().With(new ExitEffect(names, new ComputedExit(ComputedOutcome?.ToJsonString() ?? "null", $"'{context.NodeId}'"))));
        }
        if (!string.IsNullOrWhiteSpace(Outcome) && hasListed)
            return new(Fault(OutcomeConflictFaultCode, $"Complete node '{context.NodeId}' sets both 'outcome' and 'outcomes'."));
        if (hasListed)
        {
            if (listed!.Any(item => item is not JsonValue entry || entry.GetValueKind() != System.Text.Json.JsonValueKind.String || string.IsNullOrWhiteSpace(entry.GetValue<string>())))
                return new(Fault(OutcomeRequiredFaultCode, $"Complete node '{context.NodeId}' lists a blank boundary outcome in 'outcomes'; every entry must name one."));
            return new(Complete().With(new ExitEffect([.. listed.Select(item => item!.GetValue<string>()).Distinct(StringComparer.Ordinal)])));
        }
        return new(string.IsNullOrWhiteSpace(Outcome)
            ? Fault(OutcomeRequiredFaultCode, $"Complete node '{context.NodeId}' has no boundary outcome.")
            : Complete().With(new ExitEffect([Outcome])));
    }
}
