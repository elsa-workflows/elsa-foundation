using Elsa.Activities;
using Elsa.Activities.ControlFlow.Loops;
using Elsa.Activities.If.Models;
using Elsa.Activities.Parallel.Models;
using Elsa.Activities.Switch.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Models;
using DoActivity = Elsa.Activities.Do.Activities.Do;
using ForActivity = Elsa.Activities.For.Activities.For;
using ForEachActivity = Elsa.Activities.ForEach.Activities.ForEach;
using IfActivity = Elsa.Activities.If.Activities.If;
using ParallelActivity = Elsa.Activities.Parallel.Activities.Parallel;
using ParallelForEachActivity = Elsa.Activities.ParallelForEach.Activities.ParallelForEach;
using SwitchActivity = Elsa.Activities.Switch.Activities.Switch;
using WhileActivity = Elsa.Activities.While.Activities.While;

// The namespace of the builder these methods extend, so that a workflow class needs no extra using.
namespace Elsa.Workflows;

/// <summary>
/// Branches, loops and parallel steps for workflows written in C#. The delegates only describe the steps: each one runs once,
/// when the workflow is published. The conditions are evaluated when the workflow runs.
/// </summary>
public static class ControlFlowBuilderExtensions
{
    /// <summary>Runs <paramref name="then"/> when the condition is true, and otherwise <paramref name="else"/>.</summary>
    public static void If(
        this ISequenceBuilder sequence,
        WorkflowValue<bool> condition,
        Action<ISequenceBuilder> then,
        Action<ISequenceBuilder>? @else = null,
        string? nodeId = null) =>
        Add<IfActivity>(sequence, IfActivity.StructureKind, IfActivity.StructureSchemaVersion,
            slots => new IfAuthoredStructure(slots.Sequence("then", then), @else is null ? null : slots.Sequence("else", @else)),
            inputs => inputs.From(nameof(IfActivity.Condition), condition), nodeId);

    /// <summary>
    /// Runs the case whose key equals <paramref name="value"/>, and otherwise <paramref name="default"/>. Upper and lower case differ.
    /// </summary>
    public static void Switch(
        this ISequenceBuilder sequence,
        WorkflowValue<string> value,
        Dictionary<string, Action<ISequenceBuilder>> cases,
        Action<ISequenceBuilder>? @default = null,
        string? nodeId = null) =>
        Add<SwitchActivity>(sequence, SwitchActivity.StructureKind, SwitchActivity.StructureSchemaVersion,
            slots => new SwitchAuthoredStructure(
                cases.Select((item, index) =>
                {
                    var name = $"case-{index + 1}";
                    return new SwitchAuthoredCase(item.Key, slots.Sequence(name, item.Value)) { CaseId = name };
                }).ToArray(),
                @default is null ? null : slots.Sequence("default", @default)),
            inputs => inputs.From(nameof(SwitchActivity.Value), value), nodeId);

    /// <summary>Repeats the body as long as the condition is true. The condition is checked before each pass.</summary>
    public static void While(
        this ISequenceBuilder sequence,
        WorkflowValue<bool> condition,
        Action<ISequenceBuilder> body,
        string? nodeId = null) =>
        Add<WhileActivity>(sequence, WhileActivity.StructureKind, WhileActivity.StructureSchemaVersion,
            slots => new LoopAuthoredStructure(slots.Sequence("body", body)),
            inputs => inputs.From(nameof(WhileActivity.Condition), condition), nodeId);

    /// <summary>Runs the body, and repeats it as long as the condition is true. The condition is checked after each pass.</summary>
    public static void DoWhile(
        this ISequenceBuilder sequence,
        Action<ISequenceBuilder> body,
        WorkflowValue<bool> condition,
        string? nodeId = null) =>
        Add<DoActivity>(sequence, DoActivity.StructureKind, DoActivity.StructureSchemaVersion,
            slots => new LoopAuthoredStructure(slots.Sequence("body", body)),
            inputs => inputs.From(nameof(DoActivity.Condition), condition), nodeId);

    /// <summary>Counts from <paramref name="start"/> up to, but not including, <paramref name="end"/>. The body gets the current number.</summary>
    public static void For(
        this ISequenceBuilder sequence,
        ActivityArgument<int> start,
        ActivityArgument<int> end,
        Action<ISequenceBuilder, WorkflowValue<int>> body,
        ActivityArgument<int> step = default,
        string? nodeId = null) =>
        Add<ForActivity>(sequence, ForActivity.StructureKind, ForActivity.StructureSchemaVersion,
            slots => new LoopAuthoredStructure(slots.Sequence("body",
                pass => body(pass, slots.Variable<int>(ForActivity.IndexVariableName, pass)))),
            inputs => inputs
                .Set(nameof(ForActivity.Start), start)
                .Set(nameof(ForActivity.End), end)
                .Set(nameof(ForActivity.Step), step), nodeId);

    /// <summary>Runs the body for each item, one after the other. The body gets the current item.</summary>
    public static void ForEach<T>(
        this ISequenceBuilder sequence,
        IWorkflowValue<IEnumerable<T>> items,
        Action<ISequenceBuilder, WorkflowValue<T>> body,
        string? nodeId = null) =>
        Add<ForEachActivity>(sequence, ForEachActivity.StructureKind, ForEachActivity.StructureSchemaVersion,
            slots => new LoopAuthoredStructure(slots.Sequence("body",
                pass => body(pass, slots.Variable<T>(ForEachActivity.CurrentItemVariableName, pass)))),
            inputs => inputs.From(nameof(ForEachActivity.Collection), items), nodeId);

    /// <summary>Runs the body for each item, up to <paramref name="maxDegreeOfParallelism"/> items at the same time (16 when not set).</summary>
    public static void ParallelForEach<T>(
        this ISequenceBuilder sequence,
        IWorkflowValue<IEnumerable<T>> items,
        Action<ISequenceBuilder, WorkflowValue<T>> body,
        ActivityArgument<int> maxDegreeOfParallelism = default,
        string? nodeId = null) =>
        Add<ParallelForEachActivity>(sequence, ParallelForEachActivity.StructureKind, ParallelForEachActivity.StructureSchemaVersion,
            slots => new LoopAuthoredStructure(slots.Sequence("body",
                pass => body(pass, slots.Variable<T>(LoopItems.ItemVariableName, pass)))),
            inputs => inputs
                .From(nameof(ParallelForEachActivity.Collection), items)
                .Set(nameof(ParallelForEachActivity.MaxDegreeOfParallelism), maxDegreeOfParallelism), nodeId);

    /// <summary>Starts all branches, and continues when every branch has finished.</summary>
    public static void Parallel(this ISequenceBuilder sequence, params Action<ISequenceBuilder>[] branches) =>
        Add<ParallelActivity>(sequence, ParallelActivity.StructureKind, ParallelActivity.StructureSchemaVersion,
            slots => new ParallelAuthoredStructure(branches.Select((branch, index) =>
            {
                var name = $"branch-{index + 1}";
                return new ParallelAuthoredBranch(name, slots.Sequence(name, branch));
            }).ToArray()));

    private static void Add<TActivity>(
        ISequenceBuilder sequence,
        string structureKind,
        string structureVersion,
        Func<IActivityStructureBuilder, object> structure,
        Action<IActivityInputBuilder<TActivity>>? inputs = null,
        string? nodeId = null) =>
        sequence.AddStructured<TActivity, ActivityUnit>(
            slots => new ActivityNodeStructure(structureKind, structureVersion, JsonConversionContract.SerializeToElement(structure(slots))),
            inputs,
            nodeId);
}
