extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.ControlFlow.Exceptions;
using Elsa.Activities.ControlFlow.Results;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Switch.Internal;
using Elsa.Activities.Switch.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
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
[Contracts.RepeatableCompositeInputs]
[Activity(TypeKey, Icon = Icon)]
[Version("4.2.0")]
[ActivityStructure("elsa.switch.structure", "2.0.0")]
[Contracts.ReadsCompositeStructureVersion("1.0.0")]
[ActivityOutcome(ActivityOutcomes.Default)]
[ActivityOutcome(ActivityOutcomes.Break)]
[SelectsOutcomeOnEveryCompletion]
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
public sealed class Switch : Contracts.CompositeActivity, IActivity, IActivityResult<ActivityUnit>, Contracts.ICompositePublicationValidation
{
    private const string TypeKey = "Elsa.Switch";
    private const string Icon = "Split";
    private const string CaseSlotKey = "Switch.Case";
    private const string CaseSlotTemplate = "Switch.Case[{match}]";
    private const string ValueDescription = "Used by retained literal-match cases. Configure new cases with their own conditions.";

    public const string DefaultSlotName = "Switch.Default";
    public const string CaseSlotPrefix = "Switch.Case[";
    public const string CaseSlotSuffix = "]";
    public const string StructureKind = "elsa.switch.structure";
    public const string LegacyStructureSchemaVersion = "1.0.0";
    public const string StructureSchemaVersion = "2.0.0";

    /// <summary>Builds the named child slot for a case's branch from its match value.</summary>
    public static string CaseSlotName(string match) => $"{CaseSlotPrefix}{match}{CaseSlotSuffix}";

    /// <summary>The value matched against each case's declared match value to select the branch to run.</summary>
    [ActivityInput(Key = nameof(Value), Tier = InputTier.Optional,
        Description = ValueDescription)]
    public string? Value { get; set; }

    public static string ConditionInputKey(string caseId) => $"Case:{caseId}:Condition";

    internal static Contracts.ActivityRegistration Register() => ControlFlowRegistration.Create<Switch>(
        TypeKey, Icon, new(StructureKind, StructureSchemaVersion),
        [
            ControlFlowRegistration.Input<string>(nameof(Value)) with
            {
                IsNullable = true,
                Tier = Contracts.InputTier.Optional,
                Description = ValueDescription
            }
        ],
        [
            new(CaseSlotKey, ActivityChildSlotCardinalities.Single, "cases", "Cases")
            {
                CollectionProperty = "cases",
                ChildProperty = "activity",
                LabelProperty = "match",
                ItemIdProperty = "caseId",
                ConditionProperty = "condition",
                SlotNameTemplate = CaseSlotTemplate
            },
            new(DefaultSlotName, ActivityChildSlotCardinalities.Single, "default", "Default")
        ],
        [ActivityOutcomes.Default, ActivityOutcomes.Break]);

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

    public override JsonElement? PrepareRetry(JsonElement? state, Contracts.ChildActivation child)
    {
        // Switch schedules its selected children without tags. Keep the original selection and remaining children.
        if (child.Tag is not null) return null;
        var selection = state?.Deserialize<Selection>(StateJson);
        return selection?.Pending?.Contains(child.Child, StringComparer.Ordinal) == true ? state : null;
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
}
