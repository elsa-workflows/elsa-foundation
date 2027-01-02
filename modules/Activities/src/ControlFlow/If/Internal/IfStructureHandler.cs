using Elsa.Workflows.Design.Core.Composition;
using System.Text.Json;
using Elsa.Activities.If.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using IfActivity = Elsa.Activities.If.Activities.If;

namespace Elsa.Activities.If.Internal;

/// <summary>
/// Design-side handler that projects and compiles the <c>If</c> activity's <c>Then</c> / <c>Else</c>
/// named branch slots. Lives in the activity module (which references <c>Elsa.Workflows.Design.Core</c>);
/// the runtime <c>If</c> activity class references no Design types, preserving the runtime/design split.
/// </summary>
internal sealed class IfStructureHandler : IActivityStructureHandler, IActivityExecutionProjection
{
    public IReadOnlyList<Occurrence> ParticipatingChildren(Occurrence parent)
    {
        if (parent.Boolean(nameof(IfActivity.Condition), whenMissing: false) is not { } condition)
            return parent.Children;
        var slot = condition ? IfActivity.ThenSlotName : IfActivity.ElseSlotName;
        return parent.Children.Where(child => child.Slot == slot).ToArray();
    }

    private static readonly JsonSerializerOptions SerializerOptions = new(Elsa.Serialization.Core.JsonBaseline.Options)
    {
        // Authored ArgumentState.Conversion enums (AuthoredValueConversionMode) arrive as camelCase
        // strings from the global web JSON options; nested structure payload reads must match.
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public string Kind => IfActivity.StructureKind;

    public string SchemaVersion => IfActivity.StructureSchemaVersion;

    public Type AuthoredPayloadType => typeof(IfAuthoredStructure);

    public IReadOnlyCollection<ActivityChildProjection> ProjectChildren(ActivityNode activity)
    {
        var structure = ReadAuthoredStructure(activity);
        return
        [
            new ActivityChildProjection(IfActivity.ThenSlotName, ToBranch(structure.Then)),
            new ActivityChildProjection(IfActivity.ElseSlotName, ToBranch(structure.Else))
        ];
    }

    // If promises no order between its branches, so availability stays unknown. It schedules the chosen branch itself,
    // once per run, so no earlier run of a branch leads to a later one.
    public ActivityChildResultFacts AssessChildResult(ActivityNode activity, string producerChildNodeId, string consumerChildNodeId) =>
        new(ActivityChildResultAvailability.Unknown) { EarlierProducerRunCanReachConsumer = false };

    // If runs exactly one branch, once per run.
    public ActivityChildTimeRelation RelateChildren(ActivityNode activity, string firstChildNodeId, string secondChildNodeId) =>
        StringComparer.Ordinal.Equals(firstChildNodeId, secondChildNodeId)
            ? ActivityChildTimeRelation.FirstBeforeSecond
            : ActivityChildTimeRelation.MutuallyExclusive;

    public bool? CompletesAfterItsChildren(ActivityNode activity) => true;

    public ActivityNode ReplaceChildren(ActivityNode activity, IReadOnlyCollection<ActivityChildProjection> childProjections)
    {
        var then = SingleBranch(childProjections, IfActivity.ThenSlotName);
        var @else = SingleBranch(childProjections, IfActivity.ElseSlotName);
        var structure = new IfAuthoredStructure(then, @else);

        return activity with
        {
            Structure = new ActivityNodeStructure(
                IfActivity.StructureKind,
                IfActivity.StructureSchemaVersion,
                JsonSerializer.SerializeToElement(structure, SerializerOptions))
        };
    }

    public ActivityNodeStructure CompileExecutableStructure(ActivityNode activity)
    {
        var authoredStructure = ReadAuthoredStructure(activity);
        var executableStructure = new IfExecutableStructure(
            authoredStructure.Then?.NodeId,
            authoredStructure.Else?.NodeId);

        return new ActivityNodeStructure(
            IfActivity.StructureKind,
            IfActivity.StructureSchemaVersion,
            JsonSerializer.SerializeToElement(executableStructure, SerializerOptions));
    }

    public ActivityNodeStructure RemapExecutableStructure(
        ActivityNodeStructure structure,
        IReadOnlyDictionary<string, string> authoredToExecutableNodeIds)
    {
        var executable = structure.Payload.Deserialize<IfExecutableStructure>(SerializerOptions)
                         ?? throw new InvalidOperationException("If executable structure payload is invalid.");
        var remapped = new IfExecutableStructure(
            Remap(executable.Then, authoredToExecutableNodeIds),
            Remap(executable.Else, authoredToExecutableNodeIds));
        return new ActivityNodeStructure(Kind, SchemaVersion, JsonSerializer.SerializeToElement(remapped, SerializerOptions));
    }

    private static IEnumerable<ActivityNode> ToBranch(ActivityNode? branch) =>
        branch is null ? [] : [branch];

    private static ActivityNode? SingleBranch(IReadOnlyCollection<ActivityChildProjection> childProjections, string slotName)
    {
        var slot = childProjections.FirstOrDefault(slot => StringComparer.Ordinal.Equals(slot.Name, slotName));
        return slot?.Activities.FirstOrDefault();
    }

    private static IfAuthoredStructure ReadAuthoredStructure(ActivityNode activity)
    {
        if (activity.Structure is null)
            return new IfAuthoredStructure();

        return activity.Structure.Payload.Deserialize<IfAuthoredStructure>(SerializerOptions)
               ?? new IfAuthoredStructure();
    }

    private static string? Remap(string? nodeId, IReadOnlyDictionary<string, string> nodeIds) =>
        nodeId is not null && nodeIds.TryGetValue(nodeId, out var executableNodeId) ? executableNodeId : nodeId;
}
