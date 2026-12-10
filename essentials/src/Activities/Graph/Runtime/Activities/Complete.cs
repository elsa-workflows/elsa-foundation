using System.Text.Json;
using Elsa.Activities.Runtime.Core.Abstractions;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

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
[ActivityPalette(ResourceKinds = ["activity-definition-graph"], Description = "Complete ends an enclosing reusable activity and belongs inside its graph body.")]
[Activity("Elsa.Complete", Icon = "CircleCheck")]
[ActivityOutcome("Done")]
public sealed class Complete : StructuralActivity, IRuntimeStructuralActivity
{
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
    [ActivityInput(Key = ComputedOutcomeInputKey, DisplayName = "Computed outcome", Description = "An expression returning the outcome to complete with: an outcome name, a list of them, or null for Done. Leave Outcome and Outcomes empty.")]
    public object? ComputedOutcome { get; set; }

    /// <summary>The natural outcome's reference key, which a null computed outcome completes with.</summary>
    private const string DoneReferenceKey = "done";

    /// <summary>The node metadata a display name is carried under, where the compiled node has one.</summary>
    private const string DisplayNameMetadataKey = "displayName";

    /// <summary>The node metadata a placed node's invocation origin is carried under.</summary>
    private const string InvocationOriginMetadataKey = "activity.invocationOrigin";

    public ValueTask<RuntimeStructuralContinuation> ExecuteStructureAsync(IRuntimeActivityExecutionContext runtimeContext)
    {
        ArgumentNullException.ThrowIfNull(runtimeContext);
        if (IsComputed(runtimeContext.ExecutableNode))
            return ValueTask.FromResult(ExecuteComputed(runtimeContext));

        // Publication refuses a node that sets both inputs (activity.graph.complete.outcome-conflict); a node that
        // reaches run time with both anyway faults rather than silently dropping one of them.
        if (!string.IsNullOrWhiteSpace(Outcome) && Outcomes is { Count: > 0 })
        {
            return ValueTask.FromResult(RuntimeStructuralContinuation.Faulted(new ActivityFault(
                OutcomeConflictFaultCode,
                $"Complete node '{runtimeContext.ExecutableNode.ExecutableNodeId}' sets both 'outcome' and 'outcomes'.")));
        }

        if (Outcomes is { Count: > 0 } listed && listed.Any(string.IsNullOrWhiteSpace))
        {
            return ValueTask.FromResult(RuntimeStructuralContinuation.Faulted(new ActivityFault(
                OutcomeRequiredFaultCode,
                $"Complete node '{runtimeContext.ExecutableNode.ExecutableNodeId}' lists a blank boundary outcome in 'outcomes'; every entry must name one.")));
        }

        string[] outcomes = Outcomes is { Count: > 0 } several
            ? several.Distinct(StringComparer.Ordinal).ToArray()
            : string.IsNullOrWhiteSpace(Outcome) ? [] : [Outcome];
        if (outcomes.Length == 0)
        {
            return ValueTask.FromResult(RuntimeStructuralContinuation.Faulted(new ActivityFault(
                OutcomeRequiredFaultCode,
                $"Complete node '{runtimeContext.ExecutableNode.ExecutableNodeId}' has no boundary outcome.")));
        }

        return ValueTask.FromResult(Notify(runtimeContext, outcomes, computed: null));
    }

    /// <summary>
    /// Spec 1248: reads the computed value as outcome names (null → <c>done</c>; a string; a list of strings) and passes
    /// them to the boundary, which matches each against its declared outcomes. Any other value faults this node.
    /// </summary>
    private RuntimeStructuralContinuation ExecuteComputed(IRuntimeActivityExecutionContext runtimeContext)
    {
        var node = runtimeContext.ExecutableNode;
        if (!string.IsNullOrWhiteSpace(Outcome) || Outcomes is { Count: > 0 })
        {
            return RuntimeStructuralContinuation.Faulted(new ActivityFault(
                OutcomeConflictFaultCode,
                $"Complete node {Describe(node)} sets both '{ComputedOutcomeInputKey}' and a literal outcome."));
        }

        var value = ComputedOutcome switch
        {
            null => default,
            JsonElement element => element,
            var other => JsonSerializer.SerializeToElement(other, Elsa.Serialization.Core.JsonBaseline.Options)
        };
        string[]? outcomes = value.ValueKind switch
        {
            JsonValueKind.Undefined or JsonValueKind.Null => [DoneReferenceKey],
            JsonValueKind.String when value.GetString() is { Length: > 0 } name => [name],
            JsonValueKind.Array when value.GetArrayLength() > 0 && value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String && item.GetString()!.Length > 0) =>
                value.EnumerateArray().Select(item => item.GetString()!).Distinct(StringComparer.Ordinal).ToArray(),
            _ => null
        };
        if (outcomes is null)
        {
            return RuntimeStructuralContinuation.Faulted(new ActivityFault(
                ComputedOutcomeInvalidFaultCode,
                $"Complete node {Describe(node)} computed {value.GetRawText()}, which is not an outcome: it must be an outcome name, a non-empty list of outcome names, or null for done."));
        }

        return Notify(runtimeContext, outcomes, value);
    }

    private static RuntimeStructuralContinuation Notify(IRuntimeActivityExecutionContext runtimeContext, string[] outcomes, JsonElement? computed)
    {
        var payload = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [GraphCompleteNotification.OutcomePayloadKey] = outcomes[0]
        };
        if (outcomes.Length > 1)
            payload[GraphCompleteNotification.OutcomesPayloadKey] = outcomes;
        if (computed is { } value)
        {
            payload[GraphCompleteNotification.ComputedValuePayloadKey] = value.ValueKind == JsonValueKind.Undefined ? "null" : value.GetRawText();
            payload[GraphCompleteNotification.CompleteNamePayloadKey] = Label(runtimeContext.ExecutableNode);
        }
        runtimeContext.RequestAncestorNotification(
            WellKnownRuntimeActivityConsumers.GraphActivity,
            GraphCompleteNotification.Code,
            JsonSerializer.SerializeToElement(payload, Elsa.Serialization.Core.JsonBaseline.Options));
        return RuntimeStructuralContinuation.Complete();
    }

    /// <summary>
    /// Whether the node computes its outcome: <see cref="ComputedOutcome"/> is bound to an expression or another runtime
    /// source. An unbound input arrives as an absent or null literal, so only a present literal counts besides those
    /// (publication refuses a literal there, spec 1248 FR-001); an expression that evaluates to null still completes
    /// with <c>done</c>.
    /// </summary>
    private static bool IsComputed(ExecutableNode node) =>
        node.InputBindings.TryGetValue(ComputedOutcomeInputKey, out var binding) &&
        (binding.Source != RuntimeInputBindingSource.Literal || binding.Literal?.Presence == ValuePresence.Present);

    /// <summary>
    /// The name an author knows the node by: its display name, else its node id in the reusable activity's body (the
    /// innermost nested placement of its invocation origin; a placed node's executable id is derived, and its template
    /// node id is the Complete activity's own root), else its authored activity id.
    /// </summary>
    private static string Label(ExecutableNode node)
    {
        if (node.Metadata.GetValueOrDefault(DisplayNameMetadataKey) is { Length: > 0 } name)
            return name;
        if (node.Metadata.GetValueOrDefault(InvocationOriginMetadataKey) is { Length: > 0 } origin)
        {
            try
            {
                if (JsonSerializer.Deserialize<ActivityInvocationOriginSegment[]>(origin)?
                        .LastOrDefault(segment => segment.Kind == ActivityInvocationOriginSegmentKind.NestedPlacement) is { Id.Length: > 0 } placement)
                    return placement.Id;
            }
            catch (JsonException)
            {
                // An unreadable origin names nothing; the authored id stands in.
            }
        }

        return node.AuthoredActivityId;
    }

    private static string Describe(ExecutableNode node) =>
        StringComparer.Ordinal.Equals(Label(node), node.ExecutableNodeId)
            ? $"'{node.ExecutableNodeId}'"
            : $"'{Label(node)}' ({node.ExecutableNodeId})";
}
