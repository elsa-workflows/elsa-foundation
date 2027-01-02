using Elsa.Activities.Composition;
using System.Text.Json;
using Elsa.Activities.Sequence.Exceptions;
using Elsa.Workflows.Runtime.Core.Constants;

namespace Elsa.Activities.Sequence.Activities;

[Activity("Elsa.Sequence", Icon = "ListTree")]
[ActivityStructure("elsa.sequence.structure", "1.0.0", Mode = "sequence", SupportsScopedVariables = true)]
[ActivityChildSlot("Sequence.Activities", "activities", "Activities", ActivityChildSlotCardinalities.Many)]
[ActivityOutcome(ActivityOutcomes.Done)]
[ActivityOutcome(ActivityOutcomes.Break)]
[Characteristic<MayHaveExternalEffects>(false, "No direct external effect.")]
[Characteristic<MayStartWorkflow>(false, "Does not directly start a workflow.")]
[CharacteristicAttribute<MaySuspend>(false, "The sequence only schedules child work.")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public class Sequence : CompositeActivity, ICompositePublicationValidation
{
    public const string ActivitiesSlotName = "Sequence.Activities";
    public const string StructureKind = "elsa.sequence.structure";
    public const string StructureSchemaVersion = "1.0.0";

    public override IReadOnlyList<string> StartChildren(JsonElement? structure) =>
        structure is { } compiled && compiled.TryGetProperty("activities", out var activities) &&
        activities.ValueKind == JsonValueKind.Array && activities.GetArrayLength() > 0
            ? [activities[0].GetString() ?? throw new JsonException("A sequence step must have a node id.")]
            : [];

    void ICompositePublicationValidation.ValidatePublication(CompositePublication publication)
    {
        if (publication.Read<Steps>()?.Activities is { } order)
            publication.RequireChildren("Sequence", order.Select(child => (ActivitiesSlotName, (string?)child)));
    }

    public override void Execute(CompositeContext context) =>
        ScheduleOrFinish(context, OrderedChildren(context), 0);

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        var steps = OrderedChildren(context);
        var current = context.GetState<string>();
        if (!StringComparer.Ordinal.Equals(current, child.Child)) return;
        if ((child.Outcomes ?? [child.Outcome]).Contains(ActivityOutcomes.Break, StringComparer.Ordinal))
        {
            context.Complete(ActivityOutcomes.Break);
            return;
        }
        var index = Array.IndexOf(steps.ToArray(), child.Child);
        if (index < 0) throw new SequenceExecutionException("The completed child is outside the compiled Sequence.");
        ScheduleOrFinish(context, steps, index + 1);
    }

    public override JsonElement? PrepareRetry(JsonElement? state, ChildActivation child) =>
        state is { ValueKind: JsonValueKind.String } cursor && StringComparer.Ordinal.Equals(cursor.GetString(), child.Child)
            ? state
            : null;

    public override StructureMigration MigrateStructure(StructureMove move)
    {
        var before = move.From<Steps>()?.Activities ?? [];
        var after = move.To<Steps>()?.Activities ?? [];
        var current = move.State is { ValueKind: JsonValueKind.String } cursor ? cursor.GetString() : null;
        var active = Array.IndexOf(before, current);
        return active >= 0 && before.Take(active + 1).SequenceEqual(after.Take(active + 1), StringComparer.Ordinal)
            ? new(move.State)
            : base.MigrateStructure(move);
    }

    private static IReadOnlyList<string> OrderedChildren(CompositeContext context)
    {
        var slot = context.Children(ActivitiesSlotName);
        if (context.Structure<Steps>()?.Activities is not { } order) return slot;
        if (order.Length != slot.Count || !order.ToHashSet(StringComparer.Ordinal).SetEquals(slot))
            throw new SequenceExecutionException("The compiled Sequence steps must match its child slot exactly.");
        return order;
    }

    private static void ScheduleOrFinish(CompositeContext context, IReadOnlyList<string> children, int index)
    {
        if (index >= children.Count)
        {
            context.Complete();
            return;
        }
        var child = children[index];
        context.SetState(child);
        context.Schedule(child);
    }

    private sealed record Steps(string[] Activities);
}
