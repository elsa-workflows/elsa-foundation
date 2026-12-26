using System.Text.Json;

namespace Elsa.Activities.Graph.Runtime.Activities;

/// <summary>
/// Ends the nearest enclosing graph activity (reusable activity) with one of its declared boundary outcomes, from any
/// depth in its body. Composites between this node and the boundary, loops and <c>Parallel</c> included, neither see
/// nor intercept the exit; a nested graph activity is its own nearest boundary. The boundary then durably cancels the
/// rest of its body and completes with the chosen outcome, capturing its public outputs through its output mappings.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Outcome"/> is the boundary outcome's <b>reference key</b>, authored as one literal. Publication checks it
/// against the reusable activity's contract; the boundary resolves it to the runtime outcome name from its pinned
/// descriptor. The node completes itself in the same commit that sends the exit, and the exit is evaluated first, so
/// nothing connected after this node ever runs. It is unrelated to <c>Break</c>.
/// </para>
/// <para>
/// See <c>specs/237-graph-boundary-completion/contracts/complete-activity.md</c> for the emitter contract.
/// </para>
/// </remarks>
[ActivityPalette(ResourceKinds = ["activity-definition-graph"], Description = PlacementDescription)]
[Activity("Elsa.Complete", Icon = "CircleCheck")]
[ActivityOutcome("Done")]
public sealed class Complete : IActivity
{
    private const string PlacementDescription = "Complete ends an enclosing reusable activity and belongs inside its graph body.";
    private const string ComputedOutcomeDescription = "An expression returning the outcome to complete with: an outcome name, a list of them, or null for Done. Leave Outcome and Outcomes empty.";

    /// <summary>The fault code when <see cref="Outcome"/> is blank at run time.</summary>
    public const string OutcomeRequiredFaultCode = "activity.graph.complete.outcome-required";

    /// <summary>The fault code when both <see cref="Outcome"/> and <see cref="Outcomes"/> are set at run time.</summary>
    public const string OutcomeConflictFaultCode = "activity.graph.complete.outcome-conflict";

    /// <summary>
    /// The reference key of the enclosing reusable activity's boundary outcome to complete with. Leave it empty and set
    /// <see cref="Outcomes"/> to complete with several.
    /// </summary>
    [ActivityInput(Key = "outcome")]
    public string? Outcome { get; set; }

    /// <summary>
    /// The reference keys of several boundary outcomes to complete with at once, each a literal (spec 1208 FR-032). The
    /// boundary passes every one to its parent; how the paths after it join is the default join's concern.
    /// </summary>
    [ActivityInput(Key = "outcomes")]
    public ICollection<string>? Outcomes { get; set; }

    /// <summary>The fault code when a computed outcome is not an outcome name, a list of them, or null (spec 1248).</summary>
    public const string ComputedOutcomeInvalidFaultCode = "activity.graph.complete.computed-outcome-invalid";

    /// <summary>The input key of <see cref="ComputedOutcome"/>.</summary>
    public const string ComputedOutcomeInputKey = "computedOutcome";

    /// <summary>
    /// The outcome computed at run time, bound to an expression (spec 1248): an outcome's reference key or name, a list of
    /// them, or null for <c>done</c>. Publication counts it as able to complete with any emitted outcome; the boundary
    /// faults when the value names one it does not declare. Exclusive with <see cref="Outcome"/> and
    /// <see cref="Outcomes"/>.
    /// </summary>
    [ActivityInput(Key = ComputedOutcomeInputKey, DisplayName = "Computed outcome", Description = ComputedOutcomeDescription, OmitNullLiteral = true)]
    public object? ComputedOutcome
    {
        get => _computedOutcome;
        set
        {
            _computedOutcome = value;
            _hasComputedOutcome = true;
        }
    }

    private object? _computedOutcome;
    private bool _hasComputedOutcome;

    /// <summary>The natural outcome's reference key, which a null computed outcome completes with.</summary>
    private const string DoneReferenceKey = "done";

    public ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        var (outcomes, computed, failure) = ReadSelection(_hasComputedOutcome, $"'{context.ActivityId}'");
        return ValueTask.FromResult(failure is { } fault
            ? new ActivityTransition(ActivityTransitionKind.Fault, Fault: fault)
            : new ActivityTransition(ActivityTransitionKind.Complete)
                .With([.. outcomes.Select(outcome => computed is { } selection
                    ? new Effect.BodyExit(outcome) { ComputedSelection = selection }
                    : Effect.Exit(outcome))]));
    }

    private (string[] Outcomes, JsonElement? Computed, ActivityFault? Fault) ReadSelection(bool computed, string label)
    {
        if (computed) return ReadComputedSelection(label);
        if (!string.IsNullOrWhiteSpace(Outcome) && Outcomes is { Count: > 0 })
            return ([], null, new(OutcomeConflictFaultCode, $"Complete node {label} sets both 'outcome' and 'outcomes'."));

        if (Outcomes is { Count: > 0 } listed && listed.Any(string.IsNullOrWhiteSpace))
            return ([], null, new(OutcomeRequiredFaultCode,
                $"Complete node {label} lists a blank boundary outcome in 'outcomes'; every entry must name one."));

        string[] outcomes = Outcomes is { Count: > 0 } several
            ? several.Distinct(StringComparer.Ordinal).ToArray()
            : string.IsNullOrWhiteSpace(Outcome) ? [] : [Outcome];
        return outcomes.Length == 0
            ? ([], null, new(OutcomeRequiredFaultCode, $"Complete node {label} has no boundary outcome."))
            : (outcomes, null, null);
    }

    /// <summary>
    /// Spec 1248: reads the computed value as outcome names (null → <c>done</c>; a string; a list of strings) and passes
    /// them to the boundary, which matches each against its declared outcomes. Any other value faults this node.
    /// </summary>
    private (string[] Outcomes, JsonElement? Computed, ActivityFault? Fault) ReadComputedSelection(string label)
    {
        if (!string.IsNullOrWhiteSpace(Outcome) || Outcomes is { Count: > 0 })
            return ([], null, new(OutcomeConflictFaultCode, $"Complete node {label} sets both '{ComputedOutcomeInputKey}' and a literal outcome."));

        var value = ComputedOutcome switch
        {
            JsonElement { ValueKind: not JsonValueKind.Undefined } element => element,
            null or JsonElement => JsonSerializer.SerializeToElement<object?>(null),
            var other => JsonSerializer.SerializeToElement(other, Elsa.Serialization.Core.JsonBaseline.Options)
        };
        string[]? outcomes = value.ValueKind switch
        {
            JsonValueKind.Null => [DoneReferenceKey],
            JsonValueKind.String when value.GetString() is { Length: > 0 } name => [name],
            JsonValueKind.Array when value.GetArrayLength() > 0 && value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String && item.GetString()!.Length > 0) =>
                value.EnumerateArray().Select(item => item.GetString()!).Distinct(StringComparer.Ordinal).ToArray(),
            _ => null
        };
        return outcomes is null
            ? ([], null, new(ComputedOutcomeInvalidFaultCode,
                $"Complete node {label} computed {value.GetRawText()}, which is not an outcome: it must be an outcome name, a non-empty list of outcome names, or null for done."))
            : (outcomes, value, null);
    }
}
