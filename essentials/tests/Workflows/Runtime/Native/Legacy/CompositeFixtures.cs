using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Kernel.Graph;


namespace Kernel.Native;

/// <summary>Stateless: the next child follows from the position of the one that completed.</summary>
[InterventionParent(1), EffectFree]
public sealed class Sequence : CompositeActivity, IInterventionParent, IPrototypeStartChildren, IPrototypeStructureMigration, IPrototypeCompositeDefinition
{
    void IPrototypeCompositeDefinition.Map(PrototypeCompositeDefinition context)
    {
        var structure = context.StructureVersion is null ? null : context.ReadStructure<PublishedSequence>("Sequence", "elsa.sequence.structure", "1.0.0");
        if (structure?.Variables is { Count: > 0 })
            throw context.Refuse("The container declares its own variables, which this host does not map yet. Declare them on the workflow.");
        foreach (var child in structure?.Activities ?? context.Children("Sequence.Activities")) context.Place(child);
    }

    private sealed record PublishedSequence(IReadOnlyList<string>? Activities, IReadOnlyList<JsonElement>? Variables);

    IEnumerable<Node> IPrototypeStartChildren.StartChildren(Node node) => node.Children.Take(1);

    StructuredMigrationFinding? IPrototypeStructureMigration.ValidateStructure(Node before, Node after,
        IReadOnlyList<string[]> selections, bool scheduledOnly)
    {
        if (scheduledOnly || PrototypeCompositeShape.SameChildren(before.Children, after.Children)) return null;
        if (selections.Count == 0) return StructuredMigrationFinding.SequencePrefix;
        foreach (var selection in selections)
        {
            if (selection.Length != 1) return StructuredMigrationFinding.SequencePrefix;
            var index = before.Children.FindIndex(child => child.Id == selection[0]);
            if (index < 0 || !PrototypeCompositeShape.SameChildren(before.Children.Take(index + 1), after.Children.Take(index + 1)))
                return StructuredMigrationFinding.SequencePrefix;
        }
        return null;
    }

    System.Text.Json.Nodes.JsonNode? IInterventionParent.PrepareRetry(Node definition, System.Text.Json.Nodes.JsonNode? state, RetryChild child)
    {
        if (state is not null || definition.Children.Count(n => n.Id == child.Node) != 1)
            throw new InvalidOperationException("Invalid sequence retry obligation.");
        return null;
    }
    protected internal override void Execute(CompositeContext context)
    {
        if (context.Children.Count == 0) context.Complete();
        else context.Schedule(context.Children[0]);
    }

    protected internal override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        if (child.Outcome == "Break")
        {
            context.Complete("Break");
            return;
        }
        var next = context.Children.ToList().FindIndex(c => c.Id == child.Node) + 1;
        if (next < context.Children.Count) context.Schedule(context.Children[next]);
        else context.Complete();
    }
}

/// <summary>Then and Else are the children tagged by the builder; the outcome is True or False either way, so a flowchart can route on it.</summary>
public sealed class If : CompositeActivity, IPrototypeStructureMigration, IPrototypeCompositeDefinition
{
    void IPrototypeCompositeDefinition.Map(PrototypeCompositeDefinition context)
    {
        var structure = context.ReadStructure<PublishedBranches>("If", "elsa.if.structure", "1.0.0");
        if (structure.Then is { } then) context.Place(then, "Then");
        if (structure.Else is { } otherwise) context.Place(otherwise, "Else");
    }

    private sealed record PublishedBranches(string? Then, string? Else);

    StructuredMigrationFinding? IPrototypeStructureMigration.ValidateStructure(Node before, Node after,
        IReadOnlyList<string[]> selections, bool scheduledOnly)
    {
        if (scheduledOnly || PrototypeCompositeShape.SameChildren(before.Children, after.Children)) return null;
        if (selections.Count == 0) return StructuredMigrationFinding.ChildLayout;
        foreach (var selection in selections)
        {
            if (selection.Length != 1) return StructuredMigrationFinding.ChildLayout;
            var branch = before.Children.Find(child => child.Id == selection[0]);
            if (branch is null || after.Children.FirstOrDefault(child => child.Slot == branch.Slot)?.Id != branch.Id)
                return StructuredMigrationFinding.ChildLayout;
        }
        return null;
    }

    [Input] public bool Condition { get; set; }

    protected internal override void Execute(CompositeContext context)
    {
        var outcome = Condition ? "True" : "False";
        if (context.Children.FirstOrDefault(c => c.Slot == (Condition ? "Then" : "Else")) is { } branch) context.Schedule(branch, outcome);
        else context.Complete(outcome);
    }

    // A branch that ends on Break ends the If on Break, so that the nearest loop hears of it (the old core's #299).
    protected internal override void OnChildCompleted(CompositeContext context, ChildCompleted child) =>
        context.Complete(child.Outcome == FlowchartOutcomes.Break ? FlowchartOutcomes.Break : child.Tag!);
}

/// <summary>
/// The old core's Switch: the first case whose condition holds runs, or whose label equals <see cref="Value"/> when it has
/// no condition; otherwise the default branch. Conditions are evaluated in order, only as far as the first match. The
/// Switch completes with the case's label or <see cref="DefaultOutcome"/>, also when the selected slot has no branch,
/// and with Break when its branch does.
/// <para>
/// In <see cref="MatchAny"/> mode (spec 1208 FR-031, spec 1233) every case condition is evaluated, in order, before any
/// branch starts; every matching case is selected, and the default only when none matches. Each selected case's branch is
/// scheduled at once, in case order, and the Switch completes once all of them have completed, with every matching label
/// in case order (an empty case contributes its label without a branch). A branch that ends on Break ends the Switch on
/// Break and cancels the branches still running. A branch that faults faults the Switch, as in the first-match mode.
/// </para>
/// </summary>
public sealed class Switch : CompositeActivity, IPrototypeCompositeDefinition
{
    void IPrototypeCompositeDefinition.Map(PrototypeCompositeDefinition context)
    {
        var version = context.StructureVersion is "1.0.0" ? "1.0.0" : "2.0.0";
        var structure = context.ReadStructure<PublishedSwitch>("Switch", "elsa.switch.structure", version);
        switch (structure.Mode)
        {
            case null or MatchFirst: break;
            case MatchAny: context.Node.Inputs[ModeInput] = Binding.Literal(MatchAny); break;
            case var mode:
                throw context.Refuse($"Switch mode '{mode}' does not run on this host, which runs {MatchFirst} and {MatchAny}. Choose one of them.");
        }
        foreach (var item in structure.Cases ?? [])
        {
            Binding? condition = null;
            if (item.ConditionInputKey is { } key)
            {
                if (!context.TryReadInput(key, out condition))
                    throw context.Refuse($"Case '{item.Match}' names condition input '{key}', which the node does not bind. Give the case a condition, or publish again.");
                condition ??= Binding.Literal(false);
            }
            context.Node.Cases.Add(new(item.Match, condition));
            if (item.Activity is { } branch) context.Place(branch, CaseSlot(item.Match));
        }
        if (structure.Default is { } otherwise) context.Place(otherwise, DefaultSlot);
    }

    private sealed record PublishedSwitch(IReadOnlyList<PublishedCase>? Cases, string? Default, string? Mode = null);
    private sealed record PublishedCase(string Match, string? Activity, string? ConditionInputKey);

    public const string DefaultSlot = "Default";
    public const string DefaultOutcome = "Default";
    public const string MatchFirst = "MatchFirst";
    public const string MatchAny = "MatchAny";
    public const string ModeInput = "Mode";
    public static string CaseSlot(string label) => "Case:" + label;

    /// <summary>What a case without a condition is compared with: a string, or null, which matches no case.</summary>
    [Input] public JsonNode? Value { get; set; }

    /// <summary><see cref="MatchFirst"/> (also when absent) or <see cref="MatchAny"/>; a literal, checked when the definition is registered.</summary>
    [Input] public string? Mode { get; set; }

    protected internal override void Execute(CompositeContext context)
    {
        var any = StringComparer.Ordinal.Equals(Mode, MatchAny);
        var selected = new List<string>();
        foreach (var @case in context.Node.Cases)
        {
            bool matches;
            if (@case.Condition is not { } condition)
            {
                // The value is read only when a case without a condition is reached, as on the old core, and compared as a
                // string; a number or anything else faults, where the old core needs an authored conversion.
                string? value = null;
                if (Value is not null && !(Value is JsonValue text && text.GetValueKind() == JsonValueKind.String && text.TryGetValue(out value)))
                {
                    context.Fault(new ActivityFault("switch.value.invalid", $"The Switch's value is {Value.ToJsonString()}, not a string."));
                    return;
                }
                matches = value is not null && StringComparer.Ordinal.Equals(@case.Label, value);
            }
            // A condition is a Boolean; null faults, as on the old core, where only an unbound condition is false.
            else if (context.Evaluate(condition) is JsonValue scalar && scalar.GetValueKind() is JsonValueKind.True or JsonValueKind.False) matches = scalar.GetValueKind() == JsonValueKind.True;
            else
            {
                context.Fault(new ActivityFault("switch.condition.invalid", $"The condition of case '{@case.Label}' is not a Boolean."));
                return;
            }
            if (!matches) continue;
            if (!any)
            {
                Run(context, CaseSlot(@case.Label), @case.Label);
                return;
            }
            selected.Add(@case.Label);
        }
        if (selected.Count == 0)
        {
            Run(context, DefaultSlot, DefaultOutcome);
            return;
        }
        // Every selected branch starts now, in case order; none waits for an earlier one to finish.
        var state = new SwitchState { Selected = selected };
        foreach (var label in selected)
            if (context.Children.FirstOrDefault(c => c.Slot == CaseSlot(label)) is { } branch) state.Pending.Add(context.Schedule(branch));
        if (state.Pending.Count == 0) context.Complete(selected, null);
        else context.SetState(state);
    }

    protected internal override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        if (child.Outcome == FlowchartOutcomes.Break) { context.Complete(FlowchartOutcomes.Break); return; }     // also cancels the branches still running
        if (context.ReadState<SwitchState>() is { } state)
        {
            // Several selected branches: the Switch completes once, when the last of them has, with every selected label.
            if (!state.Pending.Remove(child.Frame)) return;
            if (state.Pending.Count == 0) context.Complete(state.Selected, null);
            else context.SetState(state);
            return;
        }
        var slot = context.Children.First(c => c.Id == child.Node).Slot!;
        context.Complete(slot == DefaultSlot ? DefaultOutcome : slot["Case:".Length..]);
    }

    private static void Run(CompositeContext context, string slot, string outcome)
    {
        if (context.Children.FirstOrDefault(c => c.Slot == slot) is { } branch) context.Schedule(branch);
        else context.Complete(outcome);
    }

    /// <summary>The definition's own rules, checked when it is registered: unique labels (an empty one too, as the old core allows), and one branch per case or default.</summary>
    void IPrototypeCompositeDefinition.Validate(Node node, string workflow)
    {
        if (node.Inputs.TryGetValue(ModeInput, out var mode) &&
            !(mode is LiteralBinding { Value: JsonValue text } && text.TryGetValue<string>(out var name) && name is MatchFirst or MatchAny))
            throw new InvalidOperationException($"Switch '{node.Id}' in '{workflow}' needs a literal mode, {MatchFirst} or {MatchAny}.");
        var labels = new HashSet<string>(StringComparer.Ordinal);
        foreach (var @case in node.Cases)
            if (@case.Label is null || !labels.Add(@case.Label))
                throw new InvalidOperationException($"Switch '{node.Id}' in '{workflow}' needs unique case labels ('{@case.Label}').");
        var slots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var child in node.Children)
            if (child.Slot is not { } slot || !(slot == DefaultSlot || slot.StartsWith("Case:", StringComparison.Ordinal) && labels.Contains(slot["Case:".Length..])) || !slots.Add(slot))
                throw new InvalidOperationException($"Child '{child.Id}' of Switch '{node.Id}' in '{workflow}' must fill one case's slot or the default, once ('{child.Slot}').");
    }
}

/// <summary>A MatchAny Switch's frame: the labels it selected, in case order, and the branches still running.</summary>
public sealed record SwitchState
{
    public List<string> Selected { get; set; } = [];
    public List<string> Pending { get; set; } = [];
}

/// <summary>A For loop's range, pinned when it starts, and the index of the pass that runs.</summary>
public sealed record ForState
{
    public int Index { get; set; }
    public int End { get; set; }
    public int Step { get; set; }
    public bool EndInclusive { get; set; }
}

/// <summary>
/// The old core's For: the body runs once per index from <see cref="Start"/>, by <see cref="Step"/>, up to
/// <see cref="End"/> (exclusive unless <see cref="EndInclusive"/>), each pass in an iteration scope that declares
/// <see cref="IndexVariable"/>. The range is read once, when the loop starts, as the old core pins it, so the index only
/// moves one way and no two passes share it. A step away from the end runs nothing; a zero step faults. Break ends the loop.
/// </summary>
public sealed class For : CompositeActivity, IPrototypeEntryOnlyInputs, IPrototypeCompositeDefinition
{
    void IPrototypeCompositeDefinition.Map(PrototypeCompositeDefinition context) =>
        PrototypeCompositeShape.PlaceLoopBody(context, "For", "elsa.for.structure");

    IReadOnlyList<PrototypeIterationValue> IPrototypeCompositeDefinition.IterationValues => [new(IndexVariable)];

    /// <summary>The variable each pass declares: the old core's <c>index</c>, named as on the old core, as the Native ForEach names its own (currentItem, currentIndex).</summary>
    public const string IndexVariable = "index";

    [Input] public int Start { get; set; }
    [Input] public int End { get; set; }
    [Input] public int Step { get; set; } = 1;
    [Input] public bool EndInclusive { get; set; }

    /// <summary>The body's iteration is its committed scope's index (round 5 C); a pinned range never repeats one.</summary>
    protected internal override string? IterationOf(JsonNode? state, string? childTag, IReadOnlyDictionary<string, JsonNode?>? childScope, string? childLexicalScope) =>
        childScope is not null && childScope.TryGetValue(IndexVariable, out var index) && index is JsonValue v && v.TryGetValue<int>(out var i) ? i.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

    protected internal override void Execute(CompositeContext context)
    {
        if (Step == 0) { context.Fault(new ActivityFault("for.step.invalid", "A For loop's step must not be zero.")); return; }
        Next(context, new ForState { End = End, Step = Step, EndInclusive = EndInclusive }, Start);
    }

    protected internal override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        if (child.Faulted || context.DescendantFaulted) { context.CompleteFaulted(); return; }     // no further pass after a fault in the body (ADR 0101 decision 3)
        if (child.Outcome == FlowchartOutcomes.Break) { context.Complete(); return; }
        var range = context.GetState<ForState>();
        Next(context, range, (long)range.Index + range.Step);
    }

    private static void Next(CompositeContext context, ForState range, long index)
    {
        var within = range.Step > 0 ? range.EndInclusive ? index <= range.End : index < range.End : range.EndInclusive ? index >= range.End : index > range.End;
        if (!within || context.Children.Count == 0) { context.Complete(); return; }
        range.Index = (int)index;
        context.SetState(range);
        context.Schedule(context.Children[0], scope: new Dictionary<string, JsonNode?> { [IndexVariable] = (int)index });
    }
}

/// <summary>
/// The old core's Do: the body runs once before the condition is read, then again while <see cref="Condition"/> holds
/// after a pass. Break ends the loop without reading the condition.
/// </summary>
public sealed class Do : CompositeActivity, IPrototypeCompositeDefinition
{
    void IPrototypeCompositeDefinition.Map(PrototypeCompositeDefinition context) =>
        PrototypeCompositeShape.PlaceLoopBody(context, "Do", "elsa.do.structure");

    [Input] public bool Condition { get; set; }

    /// <summary>The body's iteration is this loop's committed pass count (round 5 C), as While's.</summary>
    protected internal override string? IterationOf(JsonNode? state, string? childTag, IReadOnlyDictionary<string, JsonNode?>? childScope, string? childLexicalScope) =>
        (Values.To<WhileState>(state)?.Iteration ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);

    protected internal override void Execute(CompositeContext context) => Next(context, new WhileState());

    protected internal override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        if (child.Faulted || context.DescendantFaulted) { context.CompleteFaulted(); return; }     // no further pass after a fault in the body (ADR 0101 decision 3)
        if (child.Outcome == FlowchartOutcomes.Break || !Condition) { context.Complete(); return; }
        Next(context, context.GetState<WhileState>());
    }

    private static void Next(CompositeContext context, WhileState state)
    {
        if (context.Children.Count == 0) { context.Complete(); return; }
        state.Iteration++;
        context.SetState(state);
        context.Schedule(context.Children[0]);
    }
}

public sealed record ParallelState
{
    public List<string> Pending { get; set; } = [];
    public int Done { get; set; }
    public int Faulted { get; set; }
    public bool Joined { get; set; }
}

/// <summary>Fork and threshold join. It counts its branches in its own state, where Elsa 4 queried the activity-state store.</summary>
[InterventionParent(1), EffectFree]
public sealed class Parallel : CompositeActivity, IInterventionParent, IPrototypeStructureMigration, IPrototypeCompositeDefinition
{
    void IPrototypeCompositeDefinition.Map(PrototypeCompositeDefinition context)
    {
        var published = context.ReadStructure<PublishedParallel>("Parallel", "elsa.parallel.structure", "1.0.0");
        var branches = published.Branches ?? [];
        if (published.Threshold is { } threshold && threshold >= 1 && threshold <= branches.Count)
        {
            if (branches.Any(branch => branch.Activity is null))
                throw context.Refuse("A Parallel with a threshold and an empty branch does not run on this host in release 1. Remove the empty branch or the threshold.");
            context.Node.Inputs["Threshold"] = Binding.Literal(threshold);
        }
        foreach (var branch in branches)
            if (branch.Activity is { } activity) context.Place(activity);
    }

    private sealed record PublishedParallel(IReadOnlyList<PublishedBranch>? Branches, int? Threshold);
    private sealed record PublishedBranch(string Name, string? Activity);

    StructuredMigrationFinding? IPrototypeStructureMigration.ValidateStructure(Node before, Node after,
        IReadOnlyList<string[]> selections, bool scheduledOnly) =>
        PrototypeCompositeShape.SameChildren(before.Children.OrderBy(child => child.Id, StringComparer.Ordinal),
            after.Children.OrderBy(child => child.Id, StringComparer.Ordinal)) ? null : StructuredMigrationFinding.ChildLayout;


    System.Text.Json.Nodes.JsonNode? IInterventionParent.PrepareRetry(Node definition, System.Text.Json.Nodes.JsonNode? state, RetryChild child)
    {
        var progress = Values.To<ParallelState>(state?.DeepClone()) ?? throw new InvalidOperationException("Missing parallel retry obligation.");
        if (progress.Joined || progress.Pending is null || progress.Done < 0 || progress.Faulted < 0 || progress.Pending.Count + progress.Done + progress.Faulted != definition.Children.Count ||
            progress.Pending.Distinct(StringComparer.Ordinal).Count() != progress.Pending.Count || progress.Pending.Count(f => f == child.Source) != 1 || progress.Pending.Contains(child.Successor) ||
            child.Tag != child.Node || definition.Children.Count(n => n.Id == child.Node) != 1)
            throw new InvalidOperationException("Invalid parallel retry obligation.");
        progress.Pending[progress.Pending.IndexOf(child.Source)] = child.Successor;
        return Values.From(progress);
    }
    [Input] public int? Threshold { get; set; }

    protected internal override void Execute(CompositeContext context)
    {
        if (context.Children.Count == 0)
        {
            context.Complete();
            return;
        }
        var state = new ParallelState();
        foreach (var branch in context.Children) state.Pending.Add(context.Schedule(branch, branch.Id));
        context.SetState(state);
    }

    protected internal override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        var state = context.GetState<ParallelState>();
        state.Pending.Remove(child.Frame);
        var guarded = !context.Flawed(NativeFlaw.JoinWithoutGuard);
        if (guarded && state.Joined) return;
        // A branch that faulted under ContinueWithIncidents counts as faulted, never toward the join (ADR 0101 decision 3).
        if (child.Faulted) state.Faulted++;
        else state.Done++;
        var threshold = Math.Clamp(Threshold ?? context.Children.Count, 1, context.Children.Count);
        if (state.Done >= threshold && !(guarded && state.Joined))
        {
            state.Joined = true;
            context.SetState(state);
            context.Join();     // records the join, completes, and cancels the branches still running
            return;
        }
        context.SetState(state);
        // With a branch faulted the threshold may be out of reach; once no branch runs, the Parallel completes.
        if (state.Faulted > 0 && state.Pending.Count == 0) context.Complete();
    }

    protected internal override void OnChildFaulted(CompositeContext context, ChildFaulted child)
    {
        var state = context.GetState<ParallelState>();
        state.Pending.Remove(child.Frame);
        state.Faulted++;
        context.SetState(state);
        var threshold = Math.Clamp(Threshold ?? context.Children.Count, 1, context.Children.Count);
        if (context.Children.Count - state.Faulted < threshold) context.Fault(child.Fault);   // the threshold can no longer be met
    }
}

public sealed record ForEachState
{
    public JsonArray Items { get; set; } = [];
    public int Index { get; set; }

    /// <summary>Whether the passes hide currentIndex, pinned on entry with the items (spec 1256); not written when false.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool HidesIndex { get; set; }
}

/// <summary>
/// Each pass runs the body in an iteration scope that declares currentItem and, unless <see cref="ExposeIndex"/> is off,
/// currentIndex (spec 1256). A pass whose index is hidden carries it in its tag, so it stays its own iteration.
/// </summary>
[InterventionParent(2)]
public sealed class ForEach : CompositeActivity, IInterventionParent, IPrototypeEntryOnlyInputs, IPrototypeStructureMigration, IPrototypeCompositeDefinition
{
    void IPrototypeCompositeDefinition.Map(PrototypeCompositeDefinition context) =>
        PrototypeCompositeShape.PlaceLoopBody(context, "ForEach", "elsa.foreach.structure");

    IReadOnlyList<PrototypeIterationValue> IPrototypeCompositeDefinition.IterationValues =>
        [new(ItemVariable), new(IndexVariable, nameof(ExposeIndex))];

    IReadOnlyDictionary<string, string> IPrototypeCompositeDefinition.InputAliases => CollectionAlias;

    private static readonly Dictionary<string, string> CollectionAlias = new(StringComparer.OrdinalIgnoreCase) { ["Collection"] = nameof(Items) };

    StructuredMigrationFinding? IPrototypeStructureMigration.ValidateStructure(Node before, Node after,
        IReadOnlyList<string[]> selections, bool scheduledOnly) => PrototypeCompositeShape.KeepSingleBody(before, after);


    private const int MaxItems = 1_000;
    private const string ItemVariable = "currentItem";
    private const string IndexVariable = "currentIndex";

    JsonNode? IInterventionParent.PrepareRetry(Node definition, JsonNode? state, RetryChild child)
    {
        var progress = Values.To<ForEachState>(state) ?? throw new InvalidOperationException("Missing iteration retry obligation.");
        if (progress.Items is null || progress.Index < 0 || progress.Index >= progress.Items.Count || definition.Children.Count != 1 || definition.Children[0].Id != child.Node ||
            child.Scope is not { } scope || (child.Tag is null) == progress.HidesIndex || scope.Count != (progress.HidesIndex ? 1 : 2) || PassOf(child.Tag, scope) != progress.Index ||
            !scope.TryGetValue(ItemVariable, out var item) || !JsonNode.DeepEquals(item, progress.Items[progress.Index]))
            throw new InvalidOperationException("Invalid iteration retry obligation.");
        return state?.DeepClone(); // only ordinary successful completion advances Index
    }
    [Input] public JsonArray? Items { get; set; }

    /// <summary>
    /// Whether the body sees the pass's index as currentIndex: on unless the JSON false, or text that reads as false, as
    /// publication reads it (LoopStructureHandler); on when not set. Read on entry and pinned with the items, as the
    /// callbacks do not read the inputs again.
    /// </summary>
    [Input] public JsonNode? ExposeIndex { get; set; } = true;

    /// <summary>The body's iteration is its pass's index: its committed scope's currentIndex, or its tag when the index is hidden (round 5 C).</summary>
    protected internal override string? IterationOf(JsonNode? state, string? childTag, IReadOnlyDictionary<string, JsonNode?>? childScope, string? childLexicalScope) =>
        PassOf(childTag, childScope)?.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // A pass with its index exposed has no tag; one with the index hidden has the index as its tag and none in its scope.
    private static int? PassOf(string? tag, IReadOnlyDictionary<string, JsonNode?>? scope)
    {
        if (tag is null)
            return scope is not null && scope.TryGetValue(IndexVariable, out var index) && index is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
        return scope is not null && !scope.ContainsKey(IndexVariable) &&
               int.TryParse(tag, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var pass) ? pass : null;
    }

    private bool HidesIndex() => ExposeIndex is JsonValue value &&
        (value.GetValueKind() == JsonValueKind.False ||
         value.GetValueKind() == JsonValueKind.String && bool.TryParse(value.GetValue<string>().Trim(), out var exposed) && !exposed);

    protected internal override void Execute(CompositeContext context)
    {
        var items = Items ?? [];
        if (items.Count > MaxItems)
        {
            context.Fault(new ActivityFault("foreach.items.limit", $"ForEach accepts at most {MaxItems} items. It received {items.Count}."));
            return;
        }
        var hidesIndex = HidesIndex();
        context.SetState(new ForEachState { Items = items, HidesIndex = hidesIndex });
        Next(context, items, 0, hidesIndex);
    }

    protected internal override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        if (child.Faulted || context.DescendantFaulted) { context.CompleteFaulted(); return; }     // no further pass after a fault in the body (ADR 0101 decision 3)
        if (child.Outcome == "Break")
        {
            context.Complete();
            return;
        }
        // The checkpoint already owns the array. Advance its cursor without serializing the remaining items.
        if (context.ReadState<JsonObject>() is not { } state ||
            state[nameof(ForEachState.Items)] is not JsonArray items ||
            state[nameof(ForEachState.Index)] is not JsonValue cursor || !cursor.TryGetValue<int>(out var current))
            throw new InvalidOperationException("Invalid ForEach state.");
        var index = current + 1;
        state[nameof(ForEachState.Index)] = index;
        Next(context, items, index, state[nameof(ForEachState.HidesIndex)] is JsonValue hides && hides.GetValueKind() == JsonValueKind.True);
    }

    private static void Next(CompositeContext context, JsonArray items, int index, bool hidesIndex)
    {
        if (index >= items.Count || context.Children.Count == 0)
        {
            context.Complete();
            return;
        }
        var scope = new Dictionary<string, JsonNode?> { [ItemVariable] = items[index]?.DeepClone() };
        if (hidesIndex)
        {
            context.Schedule(context.Children[0], tag: index.ToString(System.Globalization.CultureInfo.InvariantCulture), scope: scope);
            return;
        }
        scope[IndexVariable] = index;
        context.Schedule(context.Children[0], scope: scope);
    }
}

public sealed record WhileState
{
    /// <summary>The pass of the body that runs, from 1. Committed with the instance, so a replay re-derives it (round 5 C).</summary>
    public int Iteration { get; set; }
}

/// <summary>Composite inputs are evaluated at every activation, so the condition is read again after each pass without a marker.</summary>
public sealed class While : CompositeActivity, IPrototypeStructureMigration, IPrototypeCompositeDefinition
{
    void IPrototypeCompositeDefinition.Map(PrototypeCompositeDefinition context) =>
        PrototypeCompositeShape.PlaceLoopBody(context, "While", "elsa.while.structure");

    StructuredMigrationFinding? IPrototypeStructureMigration.ValidateStructure(Node before, Node after,
        IReadOnlyList<string[]> selections, bool scheduledOnly) => PrototypeCompositeShape.KeepSingleBody(before, after);


    [Input] public bool Condition { get; set; }

    /// <summary>The body's iteration is this loop's committed pass count (round 5 C).</summary>
    protected internal override string? IterationOf(JsonNode? state, string? childTag, IReadOnlyDictionary<string, JsonNode?>? childScope, string? childLexicalScope) =>
        (Values.To<WhileState>(state)?.Iteration ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);

    protected internal override void Execute(CompositeContext context) => Next(context, new WhileState());

    protected internal override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        if (child.Faulted || context.DescendantFaulted) { context.CompleteFaulted(); return; }     // no further pass after a fault in the body (ADR 0101 decision 3)
        if (child.Outcome == "Break") { context.Complete(); return; }
        Next(context, context.GetState<WhileState>());
    }

    private void Next(CompositeContext context, WhileState state)
    {
        if (!Condition || context.Children.Count == 0) { context.Complete(); return; }
        state.Iteration++;
        context.SetState(state);
        context.Schedule(context.Children[0]);
    }
}
