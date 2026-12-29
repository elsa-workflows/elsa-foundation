using System.Text.Json;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.ControlFlow.Exceptions;
using Elsa.Activities.Switch.Internal;
using Elsa.Activities.Switch.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Activities.Switch.Activities;

/// <summary>
/// Runs the first or every case whose pinned Boolean condition is true, or the default branch when none match.
/// A case without a condition compares the pinned Value ordinally with its label. Each case owns one
/// named child slot and completes with its authored label, or with Done when the label is blank; a selected empty case
/// completes directly.
/// </summary>
/// <remarks>
/// Conditions are structure-owned inputs pinned before activation. Cases are evaluated in order (all cases for
/// MatchAny), and an unbound condition is false.
/// </remarks>
[RepeatableCompositeInputs]
[Activity("Elsa.Switch", Icon = "Split")]
[Version("4.2.0")]
[ActivityStructure("elsa.switch.structure", "2.0.0")]
[ActivityOutcome(ActivityOutcomes.Default)]
[ActivityOutcome(ActivityOutcomes.Break)]
// Spec 1256: one outcome per case, named after its label; in MatchAny mode every matching label.
[ActivityCaseOutcomes("Switch.Case", ModeProperty = SwitchModes.ModeKey, EveryMatchMode = SwitchModes.MatchAny)]
[ActivityChildSlot(
    CaseSlotKey,
    "cases",
    "Cases",
    ActivityChildSlotCardinalities.Single,
    CollectionProperty = "cases",
    ChildProperty = "activity",
    LabelProperty = "match",
    ItemIdProperty = "caseId",
    ConditionProperty = "condition",
    SlotNameTemplate = CaseSlotTemplate)]
[ActivityChildSlot(DefaultSlotName, "default", "Default", ActivityChildSlotCardinalities.Single)]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class Switch : CompositeActivity, ICompositePublicationValidation
{
    private const string CaseSlotKey = "Switch.Case";
    private const string CaseSlotTemplate = "Switch.Case[{match}]";

    public const string DefaultSlotName = "Switch.Default";
    public const string CaseSlotPrefix = "Switch.Case[";
    public const string CaseSlotSuffix = "]";
    public const string StructureKind = "elsa.switch.structure";
    public const string StructureSchemaVersion = "2.0.0";

    /// <summary>Builds the named child slot for a case's branch from its match value.</summary>
    public static string CaseSlotName(string match) => $"{CaseSlotPrefix}{match}{CaseSlotSuffix}";

    /// <summary>The value matched against each case's declared match value to select the branch to run.</summary>
    [ActivityInput(Tier = InputTier.Optional, Description = "Compared with the label of each case that has no condition of its own.")]
    public string? Value { get; set; }

    public static string ConditionInputKey(string caseId) => $"Case:{caseId}:Condition";

    public override IReadOnlyList<string> StartChildren(JsonElement? structure)
    {
        if (structure is not { } json) return [];
        var compiled = json.Deserialize<SwitchExecutableStructure>(JsonBaseline.Options) ?? new();
        if (compiled.Mode is not (null or SwitchModes.MatchAny))
            throw new CompositeStructureException("Switch mode must be MatchFirst or MatchAny. Choose one of them.");
        if (SwitchCaseRules.DuplicateMatches(compiled.Cases.Select(item => item.Match)).Any())
            throw new CompositeStructureException("Switch case labels must be unique. Rename the repeated labels.");
        if (compiled.MatchesAny && compiled.Cases.Any(item => item.Activity is not null) &&
            compiled.Cases.Any(item => ActivityOutcomeProjection.ForCase(item.Match) == ActivityOutcomes.Done))
            throw new CompositeStructureException("A MatchAny Switch with case activities cannot use the reserved case label 'Done' or a blank one. Choose another label.");
        return [];
    }

    void ICompositePublicationValidation.ValidatePublication(CompositePublication publication)
    {
        var compiled = publication.Read<SwitchExecutableStructure>() ?? throw new CompositeStructureException("Switch requires a compiled structure. Republish the workflow from source.");
        foreach (var item in compiled.Cases)
            if (item.ConditionInputKey is { } key && !publication.Inputs.Contains(key))
                throw new CompositeStructureException($"Case '{item.Match}' names condition input '{key}', which the node does not bind. Give the case a condition, or publish again.");
        publication.RequireChildren("Switch", compiled.Cases.Select(item => (CaseSlotName(item.Match), item.Activity))
            .Append((DefaultSlotName, compiled.Default)));
    }

    public override void Execute(CompositeContext context)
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
                StartSelected(context, [(ActivityOutcomeProjection.ForCase(item.Match), item.Activity, CaseSlotName(item.Match))]);
                return;
            }
            cases.Add(item);
        }
        if (cases.Count == 0)
            StartSelected(context, [(ActivityOutcomes.Default, structure.Default, DefaultSlotName)]);
        else
            StartSelected(context, [.. cases.Select(item => (ActivityOutcomeProjection.ForCase(item.Match), item.Activity, CaseSlotName(item.Match)))]);
    }

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child)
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

    public override JsonElement? PrepareRetry(JsonElement? state, ChildActivation child)
    {
        // Switch schedules its selected children without tags. Keep the original selection and remaining children.
        if (child.Tag is not null) return null;
        var selection = state?.Deserialize<Selection>(JsonBaseline.Options);
        return selection?.Pending?.Contains(child.Child, StringComparer.Ordinal) == true ? state : null;
    }

    private static void StartSelected(CompositeContext context, IReadOnlyList<(string Outcome, string? Child, string Slot)> selections)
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

    private sealed record Selection(IReadOnlyList<string> Names, List<string> Pending);
}
