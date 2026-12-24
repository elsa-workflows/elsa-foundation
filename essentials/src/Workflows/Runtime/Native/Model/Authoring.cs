using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Kernel.Native;

// The authoring surface, ported from Elsa 4 (see NATIVE.md, section 1). A leaf returns a closed transition; a stateful
// activity suspends with state and triggers and resumes on a fresh object; a composite schedules children and gets
// their callbacks. Inputs are properties bound by the definition; the output is one typed result. Activities never see
// the kernel, a store or another instance: what they want from the world is a trigger or an effect in their transition.

// ---- inputs --------------------------------------------------------------------------------------------------------

/// <summary>Where an input's value comes from.</summary>
public abstract record Binding
{
    public static Binding Literal(object? value) => new LiteralBinding(value as JsonNode ?? JsonSerializer.SerializeToNode(value));
    public static Binding Var(string name, string? path = null) => new VariableBinding(name, path);
    /// <summary>An expression the host evaluates (<see cref="HostExpressionBinding"/>).</summary>
    public static Binding Host(string language, string text, params (string Name, Binding Value)[] parameters) =>
        new HostExpressionBinding(language, text, [.. parameters.Select(p => new HostParameter(p.Name, p.Value))]);
    /// <summary>The instance's id or correlation id (<see cref="InstanceBinding"/>).</summary>
    public static Binding Instance(InstanceField field) => new InstanceBinding(field);
    public static Binding Result(string node, string? path = null) => new ResultBinding(node, path);
    public static Binding Expr(string text) => new ExpressionBinding(text);
    public static implicit operator Binding(string literal) => Literal(literal);
    public static implicit operator Binding(int literal) => Literal(literal);
    public static implicit operator Binding(long literal) => Literal(literal);
    public static implicit operator Binding(bool literal) => Literal(literal);
}

public sealed record LiteralBinding(JsonNode? Value) : Binding;
/// <summary>A variable, or a member of it by a dotted path (a workflow input's member is the variable <c>input</c>'s).</summary>
public sealed record VariableBinding(string Name, string? Path = null) : Binding
{
    /// <summary>The member picked out of the value read, or null to read it whole.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public MemberRead? Member { get; init; }
}

/// <summary>A fact of the running instance.</summary>
public sealed record InstanceBinding(InstanceField Field) : Binding;

/// <summary>
/// The instance's id, or the correlation id Set Correlation Id last set (null until then). A correlation id given when the
/// instance starts is K10's start path's to carry.
/// </summary>
public enum InstanceField { Id, CorrelationId }

/// <summary>
/// An expression the host evaluates through its portable evaluator:
/// its language, text, result type and options, and its parameters, each a binding resolved where the node
/// runs. A variable the text names is a parameter; <see cref="VariableReads"/> lists the ones it may read by a name
/// it computes.
/// </summary>
public sealed record HostExpressionBinding(string Language, string Text, IReadOnlyList<HostParameter> Parameters, string? ResultType = null, JsonObject? Options = null) : Binding
{
    /// <summary>
    /// The variables the expression may read by a name its text does not spell out (<c>variables[key]</c>, or
    /// <c>variables</c> used as a value), nearest scope first, each name once; publication reports them (spec 1222
    /// FR-009). Null when the expression has no such read: the host then serves none, and the expression reads its
    /// parameters only.
    /// </summary>
    public IReadOnlyList<HostVariableRead>? VariableReads { get; init; }

    /// <summary>The full type of a reusable default or output, as portable value metadata understood by the host.</summary>
    public JsonElement? BoundaryResultType { get; init; }
}

public sealed record HostParameter(string Name, Binding Value);

/// <summary>
/// One variable a host expression may read by a computed name: the name the script asks for, and either the variable
/// that serves it, resolved by name where the node runs, or why this host refuses the read. A refused variable faults
/// the node only when the script reads it.
/// </summary>
public sealed record HostVariableRead(string Name, string? Variable, string? Refusal = null);

/// <summary>
/// The workflow state a script node may use (#6792, spec 1264): the variables it may read and write, nearest scope first,
/// each name once, with the Native variable that serves it or why this host refuses it; the names that are read-only to
/// it (a loop's item and index); and whether it may use <c>workflowState</c> (outputs, correlation id, instance name).
/// </summary>
/// <remarks>Interim piece of ADR 0101 slice 3 (#6779): the mapper fills it from the node's pinned plans, naming no activity type.</remarks>
public sealed record ScriptAccess(IReadOnlyList<HostVariableRead> Variables, IReadOnlyList<string> ReadOnly, bool WorkflowState)
{
    // Runtime projection of the published may-write metadata. Null permits each writable visible binding.
    internal IReadOnlySet<string>? WriteTargets { get; init; }

    /// <summary>Whether two accesses give a script the same state, for the recovery comparison.</summary>
    public bool SameAs(ScriptAccess? other) => other is not null && WorkflowState == other.WorkflowState &&
        Variables.SequenceEqual(other.Variables) && ReadOnly.SequenceEqual(other.ReadOnly, StringComparer.Ordinal);
}
public sealed record ResultBinding(string Node, string? Path) : Binding
{
    /// <summary>The member picked out of the value read, or null to read it whole.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public MemberRead? Member { get; init; }
}
internal sealed record SegmentedResultBinding(string Node, IReadOnlyList<string> Segments) : Binding;
public sealed record ExpressionBinding(string Text) : Binding;

// ---- the graph -----------------------------------------------------------------------------------------------------

/// <summary>
/// What a flowchart node is besides its activity: main's gateway kinds (the graph engine's policy kinds). A node with
/// none routes on its outcome, and a node with several inbound connections is an implicit join, decided by the
/// dead-path join (main's default). The join modes are explicit: ParallelJoin and InclusiveJoin wait for every inbound
/// connection, live or dead; Merge never waits; FirstWins races its outbound branches and cancels the losers.
/// </summary>
public enum Gateway { Decision, ParallelFork, ParallelJoin, InclusiveFork, InclusiveJoin, FirstWins, Merge }

/// <summary>
/// One case of a Switch: its label, which is also the outcome the Switch completes with, and its condition. A case
/// without a condition matches when the Switch's <c>Value</c> equals its label (ordinal), as the old core's retained cases do.
/// </summary>
public sealed record SwitchCase(string Label, Binding? Condition = null);

/// <summary>
/// What a GraphActivity declares, as the old core's pinned descriptor does for a placed reusable activity: its inputs,
/// its local variables, its outputs and the outcomes it completes with. The body is the boundary's one child.
/// </summary>
public sealed record GraphBoundary
{
    public IReadOnlyList<GraphInput> Inputs { get; init; } = [];
    public IReadOnlyList<GraphVariable> Variables { get; init; } = [];
    public IReadOnlyList<GraphOutput> Outputs { get; init; } = [];

    /// <summary>The body's outcome to the boundary's, when the body ends by itself. Empty: it ends on Done.</summary>
    public IReadOnlyDictionary<string, string> OutcomeMappings { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>A Complete node's reference key to the boundary's outcome.</summary>
    public IReadOnlyDictionary<string, string> CompleteOutcomes { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    internal bool StoresValues => Inputs.Any(input => input.Storage is not null) || Variables.Any(variable => variable.Storage is not null) ||
        Outputs.Any(output => output.Storage is not null);
}

/// <summary>An input of a GraphActivity, bound on its node under its name; unbound, it takes its default, else it is null or, when required, refused.</summary>
public sealed record GraphInput(string Name, bool Required = false, Binding? Default = null, NativeValueStorage? Storage = null);

/// <summary>A local variable of a GraphActivity's body, initialized where its inputs are visible.</summary>
public sealed record GraphVariable(string Name, Binding? Value = null, NativeValueStorage? Storage = null);

/// <summary>
/// An output of a GraphActivity: its mapping, read where its inputs and variables are visible when it completes, or, with
/// none, what a Set Output in its body assigns it. A required one with neither faults the boundary, as on the old core.
/// </summary>
public sealed record GraphOutput(string Name, Binding? Value = null, bool Required = false, NativeValueStorage? Storage = null);

/// <summary>The value contract pinned on a Set Output assignment in a placed reusable activity.</summary>
/// <summary>
/// A write target that does not accept null (spec 1232): <paramref name="Target"/> names it in the fault,
/// "<c>VF-ACT-004: {Target} does not accept null.</c>"; <paramref name="Default"/>, when DefaultOnNull applies and the type has
/// one, is written instead.
/// </summary>
public sealed record NullContract(string Target, JsonNode? Default = null)
{
    public const string RefusedCode = "VF-ACT-004";
    public const string DefaultedCode = "VF-NULL-001";

    public bool Equals(NullContract? other) => other is not null && Target == other.Target && JsonNode.DeepEquals(Default, other.Default);
    public override int GetHashCode() => Target.GetHashCode();
}

public sealed record GraphOutputAssignment(string TypeAlias, string CollectionKind, bool IsNullable);

/// <summary>A flowchart connection from a source's outcome to a target.</summary>
public sealed record Connection(string Source, string Target, string Outcome = "Done");

/// <summary>One node of a definition: an activity type, its input bindings, its children and (for a flowchart) its connections.</summary>
public sealed class Node(string id, Type type)
{
    private static readonly ConcurrentDictionary<Type, bool> NativeFirstBurstTypes = new();

    public string Id { get; } = id;
    public Type Type { get; } = type;
    internal string? DeclaredActivityType { get; init; }
    internal IReadOnlyList<string> PrototypeAbsentCaptures { get; } = typeof(IPrototypeCaptureBehavior).IsAssignableFrom(type)
        ? ((IPrototypeCaptureBehavior)Activator.CreateInstance(type)!).PreserveAbsentCaptures : [];
    public Dictionary<string, Binding> Inputs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Node> Children { get; } = [];
    public List<Connection> Connections { get; } = [];
    /// <summary>For a flowchart: the gateway kind of a child, by its id.</summary>
    public Dictionary<string, Gateway> Gateways { get; } = new(StringComparer.Ordinal);
    /// <summary>For a Switch: its cases, in the order they are tried, and the slot each branch fills.</summary>
    public List<SwitchCase> Cases { get; } = [];
    /// <summary>For a GraphActivity: what it declares.</summary>
    public GraphBoundary? Graph { get; set; }
    /// <summary>The pinned contract on an authored reusable activity's Set Output node.</summary>
    public GraphOutputAssignment? OutputAssignment { get; set; }
    /// <summary>Output captures: variable name to a path in the result ("" is the whole result).</summary>
    public Dictionary<string, string> Captures { get; } = new(StringComparer.Ordinal);
    /// <summary>
    /// The captures, by variable name, whose captured value is converted before it is written (<see cref="Conversion"/>).
    /// A value that does not convert faults the activity, and none of its captures is written.
    /// </summary>
    public Dictionary<string, Conversion> CaptureConversions { get; } = new(StringComparer.Ordinal);
    /// <summary>
    /// The members of this node's result ("" is the whole result) that the state does not keep, because a variable that
    /// captures one or the output that declares one keeps its value elsewhere.
    /// </summary>
    public Dictionary<string, NativeValueStorage> ResultStorage { get; } = new(StringComparer.Ordinal);
    /// <summary>
    /// The null contracts of the variables this node writes, by variable name: its Set's target or its captures (spec 1232,
    /// #6794). A null written to one faults the node with <c>VF-ACT-004</c>, or writes the contract's default.
    /// </summary>
    public Dictionary<string, NullContract> NullContracts { get; } = new(StringComparer.Ordinal);
    /// <summary>The named child slot this node fills in its parent, where the parent has slots (If: Then, Else).</summary>
    public string? Slot { get; set; }
    /// <summary>The time allowed for a background activity's job.</summary>
    public TimeSpan? JobTimeout { get; init; }
    /// <summary>For a script node: the workflow state its script may use (#6792, spec 1264); null where it uses none.</summary>
    /// <remarks>Interim piece of ADR 0101 slice 3 (#6779).</remarks>
    public ScriptAccess? Script { get; set; }
    /// <summary>
    /// Strict read-modify-write (spec 1221 FR-012): a write built on a read another write has since changed faults the
    /// step, and none of its writes apply. Set by the activity type or by an engineer through the design API.
    /// </summary>
    public bool FaultsOnLostUpdate { get; init; }
    /// <summary>The exact immutable dependency selected at compilation for this Dispatch Workflow in a Test Run.</summary>
    public TestRunChildSelection? TestRunChild { get; init; }
    internal IReadOnlyDictionary<string, TestRunChildSelection> WorkflowReferencePins { get; init; } =
        new Dictionary<string, TestRunChildSelection>(StringComparer.Ordinal);
    /// <summary>For a registered leaf or composite: the .NET activity it runs.</summary>
    internal HostedActivityRef? Hosted { get; init; }
    // The pinned registration can decline the compiled binding sources before the turn reads an input.
    internal ActivityFault? PreExecutionRefusal { get; init; }
    /// <summary>
    /// For a <see cref="HostedComposite"/>: the structure publication compiled for the node (its payload), which the installed
    /// composite reads (spec 1265). Part of the node's recovery material.
    /// </summary>
    internal JsonNode? Structure { get; init; }
    internal JsonNode? PreparedStructure { get; set; }
    internal IReadOnlyList<Node> CompositeStartChildren { get; set; } = [];
    internal IReadOnlyList<Node> CompositeDirectStarts { get; set; } = [];
    internal IReadOnlyList<Node> CompositeScheduledStartPaths { get; set; } = [];
    internal IReadOnlyDictionary<string, NativeCompositeVariable>? CompositeVariables { get; set; }
    internal bool? RegisteredFirstBurst { get; init; }
    internal bool CanRunBeforeRecord => !Background && !External && Hosted is not { AccessesWorkflowState: true } && Hosted?.Secrets is not { Count: > 0 } &&
        (RegisteredFirstBurst ?? NativeFirstBurstTypes.GetOrAdd(Type, static type =>
            type.IsDefined(typeof(EffectFreeAttribute), inherit: false) ||
            type.IsDefined(typeof(TimerWaitAttribute), inherit: false)));
    internal NativeBackgroundPlacement? BackgroundPlacement { get; set; }
    internal bool Background => BackgroundPlacement is not null;
    internal bool External;
}

/// <summary>A composite's separately mapped scope declaration and the initial value used for an activation.</summary>
internal sealed record NativeCompositeVariable(JsonNode Declaration, JsonNode? InitialValue, NativeValueStorage? Storage = null);

/// <summary>Identifies the compiled executable that one isolated Dispatch Workflow may start.</summary>
public sealed record TestRunChildSelection(string ArtifactId, string Definition, string ExecutableSelection);

public sealed class Workflow
{
    /// <param name="definition">The definition this workflow is a version of (<see cref="Definition"/>); the workflow itself when null.</param>
    public Workflow(string id, Node root, IReadOnlyDictionary<string, JsonNode?>? variables = null, string? definition = null)
    {
        if (definition is not null && string.IsNullOrWhiteSpace(definition)) throw new ArgumentException("A definition cannot be blank.", nameof(definition));
        (Id, Root, Variables, Definition) = (id, root, variables ?? new Dictionary<string, JsonNode?>(), definition ?? id);
        void Index(Node node, Node? parent)
        {
            if (!Nodes.TryAdd(node.Id, node)) throw new NativeDefinitionException(node.Id, $"Node id '{node.Id}' is used twice in '{id}'.");
            try { Validate(node, parent); }
            catch (InvalidOperationException invalid) when (invalid is not NativeDefinitionException) { throw new NativeDefinitionException(node.Id, invalid.Message); }
            if (parent is not null) Parents[node.Id] = parent;
            foreach (var child in node.Children) Index(child, node);
        }

        void Validate(Node node, Node? parent)
        {
            if ((node.Type == typeof(RegisteredLeaf) || node.Type == typeof(HostedComposite)) != (node.Hosted is not null))
                throw new InvalidOperationException(node.Hosted is null
                    ? $"Hosted activity '{node.Id}' in '{id}' names no installed activity."
                    : $"Node '{node.Id}' in '{id}' names an installed activity and is no hosted activity.");
            if (node.Hosted is { } hosted && string.IsNullOrWhiteSpace(hosted.Activity))
                throw new InvalidOperationException($"Hosted activity '{node.Id}' in '{id}' names no installed activity.");
            if (node.Structure is not null && node.Type != typeof(HostedComposite))
                throw new InvalidOperationException($"Node '{node.Id}' in '{id}' carries a compiled structure and is no installed composite.");
            node.External = node.Type.IsDefined(typeof(ExternalAttribute)) || node.Hosted is { External: true } && node.Type == typeof(RegisteredLeaf);
            if (node.Type == typeof(RegisteredLeaf)) node.BackgroundPlacement = node.Hosted?.Background;
            if (node.JobTimeout is { } timeout && (!node.Background || timeout < TimeSpan.Zero))
                throw new ArgumentException($"Node '{node.Id}' requires a nonnegative timeout on a background activity.");
            if (PrototypeCompositeShape.Definition(node.Type) is { } prototype) prototype.Validate(node, id);
            else if (node.Cases.Count != 0) throw new InvalidOperationException($"Node '{node.Id}' in '{id}' has cases and is no Switch.");
            if (node.Type == typeof(GraphActivity)) GraphActivity.Validate(node, id);
            else if (node.Graph is not null) throw new InvalidOperationException($"Node '{node.Id}' in '{id}' declares a boundary and is no GraphActivity.");
            if (typeof(IPrototypeBoundaryExit).IsAssignableFrom(node.Type)) GraphActivity.ValidateExit(node, Boundary(parent), id);
            if (node.Type == typeof(SetOutput))
            {
                var boundary = Boundary(parent);
                GraphActivity.ValidateOutput(node, boundary, id);
                if (node.OutputAssignment is not null && boundary is null)
                    throw new InvalidOperationException($"Set Output '{node.Id}' in '{id}' needs an enclosing GraphActivity to assign a pinned output.");
            }
            else if (node.OutputAssignment is not null)
                throw new InvalidOperationException($"Node '{node.Id}' in '{id}' declares an output assignment and is no Set Output.");
            // A Finish names its outcome, or computes it (spec 1248 FR-006): a literal is checked here, a computed one where it runs.
            if (node.Type == typeof(Finish) && node.Inputs.GetValueOrDefault("Outcome") is var finish &&
                (finish is null || finish is LiteralBinding literal && !(literal.Value is JsonValue outcome && outcome.TryGetValue<string>(out var named) && !string.IsNullOrWhiteSpace(named))))
                throw new InvalidOperationException($"Finish '{node.Id}' in '{id}' needs an outcome: a non-blank name, or an expression.");
        }

        Index(root, null);

        Node? Boundary(Node? node)
        {
            for (; node is not null; node = Parents.GetValueOrDefault(node.Id))
                if (node.Type == typeof(GraphActivity)) return node;
            return null;
        }
    }

    // Private M0 experiment; this request is not a product incident-strategy setting.
    internal bool InterventionRequested { get; set; }

    // The host selects this only for private published activity test material.
    internal bool ReturnRootResult { get; init; }

    /// <summary>For an installed activity as the tested root: where each declared output is in its result ("" is the whole
    /// result). Null for a graph activity, whose result already is its declared outputs.</summary>
    internal IReadOnlyDictionary<string, string>? RootOutputPaths { get; init; }

    /// <summary>The workflow's id: on a publishing host, the published artifact's id, which an instance runs.</summary>
    public string Id { get; }

    /// <summary>
    /// The definition this workflow is a version of, which instance reads and schedules key on: the workflow itself unless
    /// set. Two artifacts of one definition share it.
    /// </summary>
    public string Definition { get; }

    /// <summary>Opaque identity of the exact executable this compiled workflow represents, when supplied by a publishing host.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ExecutableSelection { get; init; }

    /// <summary>
    /// Whether an <c>undefined</c> a JavaScript host expression or RunJavaScript program produces reads as null: the
    /// published executable's UndefinedAsNull policy (spec 1232). Off, an undefined expression result fails the
    /// evaluation and an undefined member of a value is dropped. A RunJavaScript program whose own value is undefined
    /// returns null either way.
    /// </summary>
    public bool UndefinedAsNull { get; init; }

    /// <summary>
    /// The name an author gave a workflow variable that the host keeps under another, by the name it is kept under. A
    /// fault or a warning that names such a variable shows the author's name. It changes no behaviour.
    /// </summary>
    public IReadOnlyDictionary<string, string> VariableLabels { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The published executable's DefaultOnNull policy (spec 1232, #6794). On, a null bound to an activity input that does not
    /// accept null takes the input type's default where it has one (Boolean, a number, an enum); off, or without a default,
    /// the activity faults with <c>VF-ACT-004</c> before it runs. Writes to typed variables follow
    /// <see cref="Node.NullContracts"/>, which the mapper pins with this policy applied.
    /// </summary>
    public bool DefaultOnNull { get; init; }

    /// <summary>
    /// The incident strategy a published workflow pinned (#6727), or null for a workflow authored on this model, whose fault
    /// ends the run at once. With one, a faulting activity records an incident. Under <see cref="IncidentStrategy.Fault"/> it
    /// stays faulted, its parent is told as without a strategy, and the run ends faulted once no scheduled work is left. Under
    /// <see cref="IncidentStrategy.ContinueWithIncidents"/> it ends with no outcome, its composite hears outcome
    /// <c>Faulted</c>, sibling branches carry on, and the run ends Finished with its incidents (ADR 0101 decision 3).
    /// </summary>
    public IncidentStrategy? IncidentStrategy { get; init; }

    public Node Root { get; }
    public IReadOnlyDictionary<string, JsonNode?> Variables { get; }

    /// <summary>The variables whose values the run's own state does not keep, by name.</summary>
    public IReadOnlyDictionary<string, NativeValueStorage> VariableStorage { get; init; } = new Dictionary<string, NativeValueStorage>(StringComparer.Ordinal);

    /// <summary>The inputs whose values the run's own state does not keep, by name.</summary>
    public IReadOnlyDictionary<string, NativeStoredInput> StoredInputs { get; init; } = new Dictionary<string, NativeStoredInput>(StringComparer.Ordinal);

    /// <summary>The outputs whose values the run's own state does not keep, by name.</summary>
    public IReadOnlyDictionary<string, NativeValueStorage> OutputStorage { get; init; } = new Dictionary<string, NativeValueStorage>(StringComparer.Ordinal);

    private bool? _storesValues;

    /// <summary>Whether anything in the workflow keeps its value outside the run's own state.</summary>
    internal bool StoresValues => _storesValues ??= VariableStorage.Count != 0 || StoredInputs.Count != 0 || OutputStorage.Count != 0 ||
        Nodes.Values.Any(node => node.ResultStorage.Count != 0 || node.Graph is { StoresValues: true } ||
            node.CompositeVariables?.Values.Any(variable => variable.Storage is not null) == true);

    /// <summary>The optionally selected published root variable, identified independently of its runtime name.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NativeCapturedVariable? CapturedVariable { get; init; }

    public Dictionary<string, Node> Nodes { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Node> Parents { get; } = new(StringComparer.Ordinal);
}

/// <summary>A definition the Native model's own rules refuse when it is built, naming the node that breaks one.</summary>
public sealed class NativeDefinitionException(string node, string message) : InvalidOperationException(message)
{
    public string Node { get; } = node;
}

/// <summary>
/// The workflows a model runs, by id, in the order they were added. A publishing host adds to it while turns read it, so
/// every read and write takes its lock, and <see cref="All"/> is a snapshot.
/// </summary>
public sealed class WorkflowRegistry
{
    private readonly Dictionary<string, Workflow> _workflows = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public WorkflowRegistry Add(Workflow workflow)
    {
        lock (_lock) _workflows[workflow.Id] = workflow;
        return this;
    }

    public Workflow Get(string id) => TryGet(id, out var w) ? w : throw new InvalidOperationException($"No workflow '{id}'.");

    /// <summary>The workflow with this id, read once, or false when none is registered.</summary>
    public bool TryGet(string id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Workflow? workflow)
    {
        lock (_lock) return _workflows.TryGetValue(id, out workflow);
    }

    /// <summary>Whether a workflow with this id is registered.</summary>
    public bool Contains(string id) => TryGet(id, out _);

    public bool Remove(string id)
    {
        lock (_lock) return _workflows.Remove(id);
    }

    public IEnumerable<Workflow> All
    {
        get { lock (_lock) return [.. _workflows.Values]; }
    }
}

/// <param name="Outcomes">The child's selection when it is not just <paramref name="Outcome"/> (<see cref="Transition.Outcomes"/>).</param>
public sealed record ChildCompleted(string Frame, string Node, string Outcome, JsonNode? Result, string? Tag, IReadOnlyList<string>? Outcomes = null)
{
    /// <summary>Every outcome the child selected, in order.</summary>
    public IReadOnlyList<string> Selection => Outcomes ?? [Outcome];

    /// <summary>
    /// The child faulted under ContinueWithIncidents (ADR 0101 decision 3): it ended with its incident and no outcome, so
    /// <see cref="Selection"/> is empty and <see cref="Outcome"/> is <c>Faulted</c>. A composite that counts its children
    /// as done tells this apart from an activity that completed on an outcome of its own named Faulted.
    /// </summary>
    public bool Faulted { get; init; }
}
public sealed record ChildFaulted(string Frame, string Node, ActivityFault Fault, string? Tag);

/// <summary>A structural activity: it schedules children and decides on their callbacks. A fresh object per callback.</summary>
public abstract class CompositeActivity : ActivityBase
{
    protected internal abstract void Execute(CompositeContext context);
    protected internal abstract void OnChildCompleted(CompositeContext context, ChildCompleted child);
    protected internal virtual void OnChildFaulted(CompositeContext context, ChildFaulted child) => context.Fault(child.Fault);

    /// <summary>
    /// Which activation of a child this is, for the effect key's iteration path (round 5 C): null when this composite
    /// runs each child once, else a number or name from this composite's committed state (a ForEach index, a While
    /// iteration, a Flowchart round and token, a StateMachine visit) that two activations of one child never share and
    /// that a replay cannot reorder. Called on a bare instance (no inputs) with the parent frame's state and the child's
    /// scheduling tag, iteration scope and lexical scope.
    /// </summary>
    protected internal virtual string? IterationOf(JsonNode? state, string? childTag, IReadOnlyDictionary<string, JsonNode?>? childScope, string? childLexicalScope) => null;
}

internal static class Hydrator
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Inputs = new();

    public static PropertyInfo[] Of(Type type) => Inputs.GetOrAdd(type, t => t.GetProperties().Where(p => p.IsDefined(typeof(InputAttribute))).ToArray());

    public static ActivityBase Create(Node node, Func<Binding, JsonNode?> evaluate, bool defaultOnNull = false, Action<string>? substituted = null)
    {
        if (node.Type == typeof(HostedComposite)) return new HostedComposite { Ref = node.Hosted! };
        var activity = (ActivityBase)Activator.CreateInstance(node.Type)!;
        foreach (var property in Of(node.Type))
            if (node.Inputs.TryGetValue(property.Name, out var binding))
            {
                JsonNode? value;
                try { value = Admit(property, evaluate(binding), defaultOnNull, substituted); }
                catch (NativeExpressionException failed) when (failed.Input is null) { throw failed.For(property.Name); }
                property.SetValue(activity, Values.To(value, property.PropertyType));
            }
        return activity;
    }

    private static readonly ConcurrentDictionary<PropertyInfo, bool> NullAccepting = new();

    /// <summary>
    /// An input's own null contract (spec 1232, #6794), as its declaration states it: a nullable value type or a reference
    /// type not declared non-null accepts null. A null for one that does not takes the type's default under DefaultOnNull,
    /// where it has one, and otherwise faults the node before it runs.
    /// </summary>
    internal static JsonNode? Admit(PropertyInfo property, JsonNode? value, bool defaultOnNull, Action<string>? substituted = null)
    {
        if (value is not null && value.GetValueKind() != System.Text.Json.JsonValueKind.Null) return value;
        if (NullAccepting.GetOrAdd(property, static input => Nullable.GetUnderlyingType(input.PropertyType) is not null ||
                !input.PropertyType.IsValueType && new NullabilityInfoContext().Create(input).WriteState is not NullabilityState.NotNull))
            return value;
        var target = $"{property.DeclaringType!.Name}'s input '{property.Name}'";
        if (defaultOnNull && TypeDefault(property.PropertyType) is { } fallback)
        {
            substituted?.Invoke(target);
            return fallback;
        }
        throw new NativeExpressionException($"{NullContract.RefusedCode}: {property.DeclaringType!.Name}'s input '{property.Name}' does not accept null.")
            { Code = NullContract.RefusedCode };
    }

    /// <summary>The default of a Boolean, a number or an enum, as spec 1232 gives one; null for any other type.</summary>
    internal static JsonNode? TypeDefault(Type type) =>
        type.IsEnum ? JsonValue.Create(Enum.GetName(type, Activator.CreateInstance(type)!) ?? "0")
        : type == typeof(bool) ? JsonValue.Create(false)
        : type.IsPrimitive && type != typeof(char) && type != typeof(IntPtr) && type != typeof(UIntPtr) || type == typeof(decimal) ? JsonValue.Create(0)
        : null;

    /// <summary>The materialized inputs of a leaf, for a background job that cannot read variables.</summary>
    public static JsonObject Snapshot(Node node, Func<Binding, JsonNode?> evaluate, bool defaultOnNull = false, Action<string>? substituted = null)
    {
        // An installed composite binds its inputs at each callback through its context, so it keeps no snapshot.
        if (node.Type == typeof(HostedComposite)) return [];
        if (node.Hosted is not null) return HostedInputs(node, evaluate);
        var snapshot = new JsonObject();
        foreach (var property in Of(node.Type))
            if (node.Inputs.TryGetValue(property.Name, out var binding))
            {
                try { snapshot[property.Name] = Admit(property, evaluate(binding), defaultOnNull, substituted)?.DeepClone(); }
                catch (NativeExpressionException failed) when (failed.Input is null) { throw failed.For(property.Name); }
            }
        return snapshot;
    }

    public static ActivityBase Create(Node node, JsonObject snapshot)
    {
        if (node.Type == typeof(HostedComposite)) return new HostedComposite { Ref = node.Hosted! };
        var activity = (ActivityBase)Activator.CreateInstance(node.Type)!;
        foreach (var property in Of(node.Type))
            if (snapshot.TryGetPropertyValue(property.Name, out var value)) property.SetValue(activity, Values.To(value, property.PropertyType));
        return activity;
    }

    /// <summary>A hosted activity's inputs: every bound input, by the key the node binds it under.</summary>
    private static JsonObject HostedInputs(Node node, Func<Binding, JsonNode?> evaluate)
    {
        var inputs = new JsonObject();
        foreach (var (name, binding) in node.Inputs.OrderBy(input => input.Key, StringComparer.Ordinal))
        {
            try
            {
                var value = evaluate(binding);
                if ((value is null || value.GetValueKind() == System.Text.Json.JsonValueKind.Null) &&
                    node.Hosted!.RequiredNullRefusals.TryGetValue(name, out var target))
                    throw new NativeExpressionException($"{NullContract.RefusedCode}: {target} does not accept null.")
                        { Code = NullContract.RefusedCode };
                inputs[name] = value?.DeepClone();
            }
            catch (NativeExpressionException failed) when (failed.Input is null) { throw failed.For(name); }
        }
        return inputs;
    }
}
