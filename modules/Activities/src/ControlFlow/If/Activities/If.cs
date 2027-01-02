using Elsa.Activities.Composition;
using System.Text.Json;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.If.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Constants;

namespace Elsa.Activities.If.Activities;

/// <summary>
/// Boolean control-flow composite. Evaluates a <see cref="Condition"/> input and schedules either the
/// <c>Then</c> branch (when true) or the <c>Else</c> branch (when false). The branches live in named
/// child slots (<see cref="ThenSlotName"/> / <see cref="ElseSlotName"/>); which slot child is the
/// <c>Then</c> branch and which is the <c>Else</c> branch is recorded in the compiled structure. The
/// composite completes with a <see cref="ActivityOutcomes.True"/> or <see cref="ActivityOutcomes.False"/>
/// outcome reflecting the evaluated condition.
/// </summary>
/// <remarks>
/// An unbound <see cref="Condition"/> resolves to <c>false</c> (the default of <c>bool</c>), so an
/// <c>If</c> with no condition wired up runs the <c>Else</c> branch and emits <see cref="ActivityOutcomes.False"/>.
/// </remarks>
[RepeatableCompositeInputs]
[Activity("Elsa.If", Icon = "GitBranch")]
[ActivityStructure("elsa.if.structure", "1.0.0")]
[ActivityOutcome(ActivityOutcomes.True)]
[ActivityOutcome(ActivityOutcomes.False)]
[ActivityOutcome(ActivityOutcomes.Break)]
[ActivityChildSlot("If.Then", "then", "Then", ActivityChildSlotCardinalities.Single)]
[ActivityChildSlot("If.Else", "else", "Else", ActivityChildSlotCardinalities.Single)]
[Characteristic<MayHaveExternalEffects>(false, "No direct external effect.")]
[Characteristic<MayStartWorkflow>(false, "Does not directly start a workflow.")]
[CharacteristicAttribute<MaySuspend>(false, "The condition only selects a branch.")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class If : CompositeActivity, ICompositePublicationValidation
{
    public const string ThenSlotName = "If.Then";
    public const string ElseSlotName = "If.Else";
    public const string StructureKind = "elsa.if.structure";
    public const string StructureSchemaVersion = "1.0.0";

    /// <summary>The boolean condition that selects the branch to run.</summary>
    [ActivityInput]
    public bool Condition { get; set; }

    void ICompositePublicationValidation.ValidatePublication(CompositePublication publication)
    {
        var compiled = publication.Read<IfExecutableStructure>() ?? throw new CompositeStructureException("If requires a compiled structure. Republish the workflow from source.");
        publication.RequireChildren("If", [(ThenSlotName, compiled.Then), (ElseSlotName, compiled.Else)]);
    }

    public override void Execute(CompositeContext context)
    {
        var condition = context.Input(nameof(Condition)) is { ValueKind: not JsonValueKind.Null } value && value.GetBoolean();
        var outcome = Outcome(condition);
        var children = context.Children(condition ? ThenSlotName : ElseSlotName);
        if (children.Count == 0)
        {
            context.Complete(outcome);
            return;
        }
        var child = children.Single();
        context.SetState(new Branch(child, condition));
        context.Schedule(child, outcome);
    }

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        var branch = context.GetState<Branch>();
        if (branch?.Child != child.Child) return;
        context.Complete((child.Outcomes ?? [child.Outcome]).Contains(ActivityOutcomes.Break, StringComparer.Ordinal)
            ? ActivityOutcomes.Break
            : Outcome(branch.Condition));
    }

    public override JsonElement? PrepareRetry(JsonElement? state, ChildActivation child)
    {
        var branch = state?.Deserialize<Branch>(JsonBaseline.Options);
        // The successor replaces the child frame while the selected branch stays committed.
        return branch is { Child.Length: > 0 } && branch.Child == child.Child && child.Tag == Outcome(branch.Condition)
            ? state
            : null;
    }

    public override StructureMigration MigrateStructure(StructureMove move)
    {
        var branch = move.State?.Deserialize<Branch>(JsonBaseline.Options);
        var before = move.From<IfExecutableStructure>();
        var after = move.To<IfExecutableStructure>();
        if (branch is not null && branch.Child == (branch.Condition ? before?.Then : before?.Else) &&
            branch.Child == (branch.Condition ? after?.Then : after?.Else))
            return new(move.State);
        return base.MigrateStructure(move);
    }

    private sealed record Branch(string Child, bool Condition);

    private static string Outcome(bool condition) => condition ? ActivityOutcomes.True : ActivityOutcomes.False;
}
