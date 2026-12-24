extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.ControlFlow.Exceptions;
using Elsa.Activities.ControlFlow.Results;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Switch.Internal;
using Elsa.Activities.Switch.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Switch.Activities;

/// <summary>
/// Runs the first or every case whose pinned Boolean condition is true, or the default branch when none match.
/// Retained legacy cases compare the pinned Value ordinally with their labels. Each case owns one
/// named child slot and completes with its authored label; a selected empty case completes directly.
/// </summary>
/// <remarks>
/// Schema 1 retains ordinary Value matching. Schema 2 uses structure-owned inputs pinned before
/// activation, evaluates cases in order (all cases for MatchAny), and treats an unbound predicate as false.
/// </remarks>
[Activity("Elsa.Switch", Icon = "Split")]
[Version("4.2.0")]
[ActivityStructure("elsa.switch.structure", "2.0.0")]
[Contracts.ReadsCompositeStructureVersion("1.0.0")]
[ActivityOutcome(ActivityOutcomes.Default)]
[ActivityOutcome(ActivityOutcomes.Break)]
[SelectsOutcomeOnEveryCompletion]
// Spec 1256: one outcome per case, named after its label; in MatchAny mode every matching label.
[ActivityCaseOutcomes("Switch.Case", ModeProperty = SwitchModes.ModeKey, EveryMatchMode = SwitchModes.MatchAny)]
[ActivityChildSlot(
    "Switch.Case",
    "cases",
    "Cases",
    ActivityChildSlotCardinalities.Single,
    CollectionProperty = "cases",
    ChildProperty = "activity",
    LabelProperty = "match",
    ItemIdProperty = "caseId",
    ConditionProperty = "condition",
    SlotNameTemplate = "Switch.Case[{match}]")]
[ActivityChildSlot("Switch.Default", "default", "Default", ActivityChildSlotCardinalities.Single)]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class Switch(IActivityExecutionStateStore? activityExecutionStateStore = null) : Contracts.CompositeActivity, IActivity, IActivityResult<ActivityUnit>, Contracts.ICompositePublicationValidation, IRuntimeStructuralActivity, IRuntimeActivityChildCompletionHandler, IRuntimeStructureInputConsumer
{
    public const string DefaultSlotName = "Switch.Default";
    public const string CaseSlotPrefix = "Switch.Case[";
    public const string CaseSlotSuffix = "]";
    public const string StructureKind = "elsa.switch.structure";
    public const string LegacyStructureSchemaVersion = "1.0.0";
    public const string StructureSchemaVersion = "2.0.0";
    private IReadOnlyDictionary<string, ValueEnvelope> _structureInputs = new Dictionary<string, ValueEnvelope>();
    private bool _structureInputsBound;

    /// <summary>Builds the named child slot for a case's branch from its match value.</summary>
    public static string CaseSlotName(string match) => $"{CaseSlotPrefix}{match}{CaseSlotSuffix}";

    /// <summary>The value matched against each case's declared match value to select the branch to run.</summary>
    [ActivityInput(Key = nameof(Value), Tier = InputTier.Optional,
        Description = "Used by retained literal-match cases. Configure new cases with their own conditions.")]
    public string? Value { get; set; }

    public static string ConditionInputKey(string caseId) => $"Case:{caseId}:Condition";

    public void BindStructureInputs(IReadOnlyDictionary<string, ValueEnvelope> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (_structureInputsBound) throw new ControlFlowExecutionException("Switch structure inputs have already been bound.");
        _structureInputs = inputs;
        _structureInputsBound = true;
    }

    ValueTask<ActivityTransition> IActivity.ExecuteAsync(ActivityExecutionContext context) =>
        throw new InvalidOperationException("Switch must be invoked through its structural callbacks.");

    public override IReadOnlyList<string> StartChildren(JsonElement? structure)
    {
        if (structure is not { } json) return [];
        var compiled = json.Deserialize<SwitchExecutableStructure>(StateJson) ?? new();
        if (compiled.Mode is not (null or SwitchModes.MatchAny))
            throw new Contracts.CompositeStructureException("Switch mode must be MatchFirst or MatchAny. Choose one of them.");
        if (SwitchCaseRules.DuplicateMatches(compiled.Cases.Select(item => item.Match)).Any())
            throw new Contracts.CompositeStructureException("Switch case labels must be unique. Rename the repeated labels.");
        if (compiled.MatchesAny && compiled.Cases.Any(item => item.Activity is not null) &&
            compiled.Cases.Any(item => item.Match == ActivityOutcomes.Done))
            throw new Contracts.CompositeStructureException("A MatchAny Switch with case activities cannot use the reserved case label 'Done'. Choose another label.");
        return [];
    }

    void Contracts.ICompositePublicationValidation.ValidatePublication(Contracts.CompositePublication publication)
    {
        var compiled = publication.Read<SwitchExecutableStructure>() ?? throw new Contracts.CompositeStructureException("Switch requires a compiled structure. Republish the workflow from source.");
        foreach (var item in compiled.Cases)
            if (item.ConditionInputKey is { } key && !publication.Inputs.Contains(key))
                throw new Contracts.CompositeStructureException($"Case '{item.Match}' names condition input '{key}', which the node does not bind. Give the case a condition, or publish again.");
        publication.RequireChildren("Switch", compiled.Cases.Select(item => (CaseSlotName(item.Match), item.Activity))
            .Append((DefaultSlotName, compiled.Default)));
    }

    public override void Execute(Contracts.CompositeContext context)
    {
        var structure = context.Structure<SwitchExecutableStructure>() ?? new();
        var cases = new List<SwitchExecutableCase>();
        foreach (var item in structure.Cases)
        {
            bool matches;
            if (item.ConditionInputKey is { } condition)
            {
                var value = context.Input(condition);
                if (value is not null && value.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    context.Fault(new("switch.condition.invalid", $"The condition of case '{item.Match}' is not a Boolean."));
                    return;
                }
                matches = value is { ValueKind: JsonValueKind.True };
            }
            else
            {
                var value = context.Input(nameof(Value));
                if (value is not null && value.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                {
                    context.Fault(new("switch.value.invalid", "The Switch's value is not a string."));
                    return;
                }
                matches = value is { ValueKind: JsonValueKind.String } scalar && StringComparer.Ordinal.Equals(item.Match, scalar.GetString());
            }
            if (!matches) continue;
            if (!structure.MatchesAny)
            {
                StartSelected(context, [(item.Match, item.Activity, CaseSlotName(item.Match))]);
                return;
            }
            cases.Add(item);
        }
        if (cases.Count == 0)
            StartSelected(context, [(ActivityOutcomes.Default, structure.Default, DefaultSlotName)]);
        else
            StartSelected(context, [.. cases.Select(item => (item.Match, item.Activity, CaseSlotName(item.Match)))]);
    }

    public override void OnChildCompleted(Contracts.CompositeContext context, Contracts.ChildCompleted child)
    {
        var state = context.GetState<Selection>() ?? throw new InvalidOperationException("Missing Switch selection.");
        if (!state.Pending.Remove(child.Child)) return;
        if ((child.Outcomes ?? [child.Outcome]).Contains(ActivityOutcomes.Break, StringComparer.Ordinal))
            context.Complete(ActivityOutcomes.Break);
        else if (state.Pending.Count == 0)
            context.CompleteWithOutcomes(state.Names);
        else
            context.SetState(state);
    }

    private static void StartSelected(Contracts.CompositeContext context, IReadOnlyList<(string Outcome, string? Child, string Slot)> selections)
    {
        var state = new Selection([.. selections.Select(item => item.Outcome)], []);
        foreach (var (_, child, slot) in selections)
        {
            if (child is null) continue;
            if (!context.Children(slot).Contains(child, StringComparer.Ordinal))
                throw new ControlFlowExecutionException($"Switch branch '{slot}' does not match its compiled slot.");
            state.Pending.Add(child);
            context.Schedule(child);
        }
        if (state.Pending.Count == 0) context.CompleteWithOutcomes(state.Names);
        else context.SetState(state);
    }

    private static readonly JsonSerializerOptions StateJson = new(JsonSerializerDefaults.Web);

    private sealed record Selection(IReadOnlyList<string> Names, List<string> Pending);

    public ValueTask<RuntimeStructuralContinuation> ExecuteStructureAsync(IRuntimeActivityExecutionContext runtimeContext)
    {
        var navigator = runtimeContext.ExecutableNode.GetOrAddRoutingStructure(SwitchNavigator.From);
        if (navigator.MatchesAny)
        {
            var matches = navigator.SelectCases(Value, _structureInputs);
            if (matches.Count > 0)
            {
                foreach (var item in matches.Where(item => item.Branch is not null))
                    ScheduleBranch(runtimeContext, item.Branch!, concurrent: true);
                return ValueTask.FromResult(matches.Any(item => item.Branch is not null)
                    ? RuntimeStructuralContinuation.Defer
                    : RuntimeStructuralContinuation.Complete(OutcomeSelection.Named(matches.Select(item => item.Match))));
            }
        }

        var selection = navigator.Select(Value, _structureInputs);
        var branch = selection.Branch;

        if (branch is null)
        {
            return ValueTask.FromResult(RuntimeStructuralContinuation.Complete(selection.Outcome));
        }

        ScheduleBranch(runtimeContext, branch, concurrent: false);

        return ValueTask.FromResult(RuntimeStructuralContinuation.Defer);
    }

    public async ValueTask<RuntimeStructuralContinuation> OnChildCompletedAsync(ActivityChildCompletedContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var runtimeContext = RequireRuntimeContext(context.ParentContext);
        var navigator = runtimeContext.ExecutableNode.GetOrAddRoutingStructure(SwitchNavigator.From);

        // Validate the completed child is one of this Switch's branches before deciding the outcome.
        var outcome = navigator.OutcomeFor(context.CompletedChildExecutableNodeId);

        if (navigator.MatchesAny)
        {
            var matches = navigator.SelectCases(Value, _structureInputs);
            var selected = matches.Where(item => item.Branch is not null).Select(item => item.Branch!.ExecutableNodeId).ToHashSet(StringComparer.Ordinal);
            if (matches.Count == 0 && navigator.Default is { } fallback)
                selected.Add(fallback.ExecutableNodeId);
            if (!selected.Contains(context.CompletedChildExecutableNodeId))
                throw new ControlFlowExecutionException("Completed child is not a selected Switch case body.");

            var parentId = runtimeContext.ActivityExecutionState.Execution.ActivityExecutionId;
            var store = activityExecutionStateStore ?? throw new InvalidOperationException("The legacy Switch callback requires an activity state store.");
            var states = await store.ListAllByParentAsync(runtimeContext.WorkflowExecutionId, parentId, runtimeContext.CancellationToken);
            var completed = states.Where(state => state.ParentActivityExecutionId == parentId
                    && state.Execution.WorkflowExecutionId == runtimeContext.WorkflowExecutionId
                    && state.Status == ActivityExecutionStatus.Completed && state.SupersededByActivityExecutionId is null)
                .ToArray();
            if (!completed.Any(state => state.Execution.ActivityExecutionId == context.CompletedChildActivityExecutionId
                    && state.Execution.ExecutableNodeId == context.CompletedChildExecutableNodeId))
                throw new ControlFlowExecutionException("Completed child does not belong to the current Switch invocation.");

            if (context.OutcomeNames.Contains(ActivityOutcomes.Break, StringComparer.Ordinal)
                || completed.Any(state => selected.Contains(state.Execution.ExecutableNodeId)
                    && state.Completion?.OutcomeNames.Contains(ActivityOutcomes.Break, StringComparer.Ordinal) == true))
            {
                runtimeContext.RequestLiveChildrenSubtreeCancellation("switch.break");
                return RuntimeStructuralContinuation.Complete(ActivityOutcomes.Break);
            }

            var successes = completed.Select(state => state.Execution.ExecutableNodeId).ToHashSet(StringComparer.Ordinal);
            return selected.IsSubsetOf(successes)
                ? RuntimeStructuralContinuation.Complete(matches.Count == 0
                    ? OutcomeSelection.Named(ActivityOutcomes.Default)
                    : OutcomeSelection.Named(matches.Select(item => item.Match)))
                : RuntimeStructuralContinuation.Defer;
        }

        // Break propagation (#299): when the selected case (or default) branch completes with a Break
        // outcome, Switch completes with Break (instead of the case's match outcome) so it bubbles up to the
        // nearest enclosing loop (which ends early). Matched by name so Switch takes no dependency on the
        // (separate) Break activity module.
        if (context.OutcomeNames.Contains(ActivityOutcomes.Break, StringComparer.Ordinal))
        {
            return RuntimeStructuralContinuation.Complete(ActivityOutcomes.Break);
        }

        return RuntimeStructuralContinuation.Complete(outcome);
    }

    private static void ScheduleBranch(IRuntimeActivityExecutionContext context, ExecutableNode branch, bool concurrent)
    {
        var parentId = context.ActivityExecutionState.Execution.ActivityExecutionId;
        var provenance = concurrent
            ? ActivitySchedulingProvenance.From(context.WorkflowExecutionId, parentId, parentId,
                branchId: StructuredExecutionIdentity.Branch(parentId, branch.ExecutableNodeId), iterationId: null,
                executionPathId: null, executionScopeId: null, schedulingCause: "switch.matchAny")
            : null;
        context.ScheduleChildActivity(branch.ExecutableNodeId, parentId,
            new Dictionary<string, string>
            {
                ["switch.parentActivityExecutionId"] = parentId,
                ["switch.targetNodeId"] = branch.ExecutableNodeId
            }, provenance);
    }

    private static IRuntimeActivityExecutionContext RequireRuntimeContext(IActivityExecutionContext context)
    {
        if (context is IRuntimeActivityExecutionContext runtimeContext)
            return runtimeContext;

        throw new ControlFlowExecutionException("Switch requires an Elsa runtime activity execution context.");
    }
}
