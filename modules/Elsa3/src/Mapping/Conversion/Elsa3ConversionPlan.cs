using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.ActivityMap;
using Elsa3.Mapping.Resolution;
using Elsa3.Models;

namespace Elsa3.Mapping.Conversion;

/// <summary>
/// What normalization decided for one definition: a plan per node, keyed by node reference, plus every diagnostic.
/// Normalization moves port children (<c>then</c>, <c>body</c>, <c>cases[].activity</c>, …) into
/// <see cref="Elsa3Activity.Activities"/> so value-flow lowering sees them; the plan remembers which slot each child
/// belongs to and the JSON path it came from.
/// </summary>
internal sealed class Elsa3ConversionPlan(Elsa3ConversionRequest request, Elsa3WorkflowDefinition definition)
{
    public Elsa.Workflows.Runtime.Core.Models.WorkflowValuePolicies ValuePolicies { get; init; } = Elsa.Workflows.Runtime.Core.Models.WorkflowValuePolicies.Off;
    public Elsa.Primitives.Models.IncidentStrategyReference? IncidentStrategy { get; set; }
    public string? ActivationStrategy { get; set; }

    /// <summary>See <see cref="Elsa3ConvertedDefinition.StartedIncidentStrategy"/>.</summary>
    public Elsa.Primitives.Models.IncidentStrategyReference? StartedIncidentStrategy { get; set; }

    /// <summary>See <see cref="Elsa3ConvertedDefinition.StartedActivationStrategy"/>.</summary>
    public string? StartedActivationStrategy { get; set; }
    public Elsa3ConversionRequest Request { get; } = request;

    /// <summary>The private, normalized clone.</summary>
    public Elsa3WorkflowDefinition Definition { get; } = definition;

    public Dictionary<Elsa3Activity, Elsa3NodePlan> Nodes { get; } = new(ReferenceEqualityComparer.Instance);

    public List<Elsa3MigrationDiagnostic> Diagnostics { get; } = [];

    /// <summary>Starting values translated once with the import's date interpretation and diagnostics.</summary>
    public Dictionary<Elsa3Variable, VariableDefinition> WorkflowVariables { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Literal outcomes named by converted Complete/End nodes of a reusable workflow, with their node ids.</summary>
    public List<(string Outcome, string NodeId, string JsonPath)> CompleteOutcomes { get; } = [];

    /// <summary>
    /// Variables an Elsa 3 ExecuteWorkflow captured its wrapped <c>Result</c> into (spec 1245 FR-010): memory id to the
    /// capturing node's id. Value-flow lowering rewrites their reads.
    /// </summary>
    public Dictionary<string, string> WrappedResults { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Captures of an output Elsa 4 does not have and whose Elsa 3 value never outlived a burst of execution (Send HTTP
    /// Request's <c>Result</c>, #6418), removed from their nodes. Value-flow lowering refuses every read of the memory slot
    /// each was captured into, or the capture itself where it cannot see every read.
    /// </summary>
    public List<Elsa3DroppedCapture> DroppedCaptures { get; } = [];

    /// <summary>Loops that store their current value in a variable, with the variable's id (<see cref="Elsa3LoopCaptures"/>).</summary>
    public List<(Elsa3Activity Loop, string VariableId)> LoopCaptures { get; } = [];

    /// <summary>The resolved authored workflow-variable types, retained from validation for reference lowering.</summary>
    public Dictionary<Elsa3Variable, Elsa.Primitives.Models.TypeReference> WorkflowVariableTypes { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The converted BulkDispatchWorkflows nodes, keyed by the bulk node (spec 1242 plan §3): the generated
    /// <c>Dispatch</c> child, the item key its correlation function reads, the wait classification and the branches.
    /// </summary>
    public Dictionary<Elsa3Activity, Elsa3BulkDispatchPlan> BulkDispatches { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Nodes inside a converted BulkDispatchWorkflows branch whose script may write a variable, found before lowering
    /// rewrites the script (spec 1242 FR-020a).
    /// </summary>
    public HashSet<Elsa3Activity> BulkDispatchBranchScriptWrites { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The bulk dispatch whose generated <c>Dispatch</c> child <paramref name="node"/> is, if any.</summary>
    public Elsa3BulkDispatchPlan? BulkDispatchOfChild(Elsa3Activity node) =>
        BulkDispatches.Values.FirstOrDefault(bulk => ReferenceEquals(bulk.Dispatch, node));

    /// <summary>
    /// The bulk dispatch whose converted <c>ChildCompleted</c> or <c>ChildFaulted</c> branch holds <paramref name="node"/>
    /// (the branch root or any node inside it), if any.
    /// </summary>
    public Elsa3BulkDispatchPlan? BulkDispatchOfBranchNode(Elsa3Activity node)
    {
        if (BulkDispatches.Count == 0)
            return null;
        Elsa3Activity? current = node;
        while (current is not null)
        {
            foreach (var bulk in BulkDispatches.Values)
            {
                if (bulk.Branches.Any(branch => ReferenceEquals(branch, current)))
                    return bulk;
            }
            current = Find(current)?.Parent;
        }
        return null;
    }

    public bool HasErrors => Diagnostics.Any(diagnostic => diagnostic.IsError);

    public Elsa3NodePlan? Find(Elsa3Activity node) => Nodes.GetValueOrDefault(node);

    /// <summary><paramref name="id"/>, or the first numbered form of it that no node has.</summary>
    public string UnusedNodeId(string id)
    {
        var taken = Nodes.Keys.Select(Elsa3ConversionDiagnostics.NodeId).ToHashSet(StringComparer.Ordinal);
        return Enumerable.Range(1, int.MaxValue).Select(attempt => attempt == 1 ? id : $"{id}-{attempt}").First(candidate => !taken.Contains(candidate));
    }

    /// <summary>The Elsa 3 name of a node's property, undoing normalization's rename to the Elsa 4 key.</summary>
    public string SourceName(Elsa3Activity node, string propertyName) =>
        Find(node)?.SourceNames.GetValueOrDefault(propertyName) ?? propertyName;

    /// <summary>The original JSON path of each node, for diagnostics raised after normalization moved port children.</summary>
    public IReadOnlyDictionary<Elsa3Activity, string> JsonPaths =>
        Nodes.ToDictionary(item => item.Key, item => item.Value.JsonPath, (IEqualityComparer<Elsa3Activity>)ReferenceEqualityComparer.Instance);
}

/// <summary>What normalization decided for one node.</summary>
internal sealed class Elsa3NodePlan(Elsa3Activity node, string jsonPath, Elsa3Activity? parent)
{
    public Elsa3Activity Node { get; } = node;

    public string JsonPath { get; } = jsonPath;

    /// <summary>The container that holds the node. A first-wins join moves its branches into a Parallel.</summary>
    public Elsa3Activity? Parent { get; set; } = parent;

    /// <summary>The Elsa 4 activity it becomes, or null when it could not be resolved (an error was reported).</summary>
    public Elsa3ResolvedActivity? Resolved { get; set; }

    /// <summary>Children by slot, in document order. A collection slot's items carry their label (branch name, match).</summary>
    public List<Elsa3SlotChild> Slots { get; } = [];

    /// <summary>The container's own variables, for a structure that supports scoped variables.</summary>
    public List<Elsa3ContainerVariable> Variables { get; } = [];

    /// <summary>Extra top-level structure payload fields (for example Parallel <c>threshold</c>).</summary>
    public Dictionary<string, object?> StructureFields { get; } = new(StringComparer.Ordinal);

    /// <summary>The intrinsic contract when the node becomes an engine intrinsic.</summary>
    public AuthoredWorkflowIntrinsic? Intrinsic { get; set; }

    /// <summary>
    /// For a node conversion synthesized (an HttpEndpoint projection, plan D-12): the Elsa 3 node and output that caused
    /// it, so a diagnostic names what the engineer can change.
    /// </summary>
    public (Elsa3Activity Node, string Output)? SynthesizedFrom { get; init; }

    /// <summary>Elsa 3 output properties that are loop variables in Elsa 4 (For.CurrentValue → <c>index</c>, …).</summary>
    public Dictionary<string, string> LoopVariables { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The Elsa 3 property name each renamed Elsa 4 key came from, for diagnostics after normalization.</summary>
    public Dictionary<string, string> SourceNames { get; } = new(StringComparer.Ordinal);

    /// <summary>The Elsa 4 keys a null member was bound to Elsa 3's value for (spec 267), which count as bound when blank.</summary>
    public Dictionary<string, string> NullEmits { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Properties a rewrite strategy wrote under an Elsa 4 key. Removing the consumed Elsa 3 structure members keeps
    /// them, even when an Elsa 3 member has the same name (Complete <c>Outcomes</c> and the Elsa 4 <c>outcomes</c> input).
    /// </summary>
    public HashSet<string> RewrittenProperties { get; } = new(StringComparer.Ordinal);

    /// <summary>The Elsa 4 key of the node's script body, rewritten in script mode, when the node runs a script.</summary>
    public string? ScriptProperty { get; set; }

    /// <summary>Selections found by the script rewriter; null means not proven, empty means no outcome setter.</summary>
    public IReadOnlyList<string>? EffectiveScriptOutcomes { get; set; }
    public bool EffectiveScriptInvalidDoneSelection { get; set; }
    public bool EffectiveScriptNativeCompletionAccess { get; set; }

    /// <summary>Whether normalization reported an error on this node.</summary>
    public bool Failed { get; set; }

    /// <summary>The flowchart construct this node is (FlowFork, FlowJoin, Start), which graph conversion consumes.</summary>
    public Elsa3GraphConstructKind? GraphConstruct { get; set; }

    /// <summary>
    /// A construct's setting, captured before normalization removes structure members: FlowFork <c>Branches</c> or
    /// FlowJoin <c>Mode</c>, as the Elsa 3 typed value. Null when unset.
    /// </summary>
    public JsonElement? GraphConstructSetting { get; set; }

    /// <summary>
    /// Synthesized nodes that run right after this one, in order (HttpEndpoint projections, plan D-12). In a flowchart,
    /// graph conversion chains them by connection; in a list slot their position already does.
    /// </summary>
    public List<Elsa3Activity> FollowedBy { get; } = [];
}

/// <summary>
/// One child placed in a slot. <see cref="Label"/> is the collection item's label (branch name, case match),
/// <see cref="ItemId"/> its identity where the slot declares one (a Switch <c>caseId</c>), and
/// <see cref="ConditionProperty"/> the node property that holds the item's lowered condition (a Switch case in
/// <c>MatchAny</c> mode, spec 1208 FR-028).
/// </summary>
internal sealed record Elsa3SlotChild(string SlotName, string? Label, Elsa3Activity? Child, string? ItemId = null, string? ConditionProperty = null);

/// <summary>How a converted BulkDispatchWorkflows decided whether its children are awaited (spec 1242 FR-013).</summary>
internal enum Elsa3BulkDispatchWait
{
    /// <summary>The member is missing: Elsa 3's default, true.</summary>
    Missing,

    /// <summary>A literal true.</summary>
    LiteralTrue,

    /// <summary>A literal false, null or a valueless literal.</summary>
    LiteralFalse,

    /// <summary>An expression, evaluated per pass on the <c>Dispatch</c> node.</summary>
    Expression
}

/// <summary>What the BulkDispatchWorkflows rewrite decided for one bulk node (spec 1242 plan §3).</summary>
internal sealed record Elsa3BulkDispatchPlan(
    Elsa3Activity Bulk,
    string BulkNodeId,
    Elsa3Activity Dispatch,
    string ItemKey,
    Elsa3BulkDispatchWait Wait,
    IReadOnlyList<Elsa3Activity> Branches)
{
    /// <summary>Whether a literal or default wait proves the children are never awaited.</summary>
    public bool NeverWaits => Wait == Elsa3BulkDispatchWait.LiteralFalse;
}

/// <summary>
/// A dropped capture of a lost output (#6418): the memory slot it wrote, the capturing node, and the refusal of the
/// capture itself, raised when value-flow lowering cannot see every read of the slot.
/// </summary>
internal sealed record Elsa3DroppedCapture(string MemoryId, string NodeId, Elsa3MigrationDiagnostic Refusal);

/// <summary>A variable a container declares: as Elsa 3 declared it, and as Elsa 4 does.</summary>
internal sealed record Elsa3ContainerVariable(Elsa3Variable Source, VariableDefinition Definition);
