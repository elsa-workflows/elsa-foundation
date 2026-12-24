extern alias ActivityContracts;

using JsonValueConversion = Elsa.Serialization.Core.JsonConversionContract;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Reflection;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using RegisteredActivityInputAttribute = ActivityContracts::Elsa.Activities.ActivityInputAttribute;

namespace Elsa.Workflows.Design.Core.Authoring;

/// <summary>
/// Describes a workflow in C#. The calls add steps, they do not run them: values are read when the workflow runs, with
/// <see cref="From{T}"/>, <see cref="Expression{T}"/>, a variable, or the result of an earlier activity.
/// </summary>
public interface IWorkflowBuilder<TRequest, TResult> : ISequenceBuilder
{
    WorkflowRequestSource<TRequest> Request { get; }
    ISequenceBuilder Sequence { get; }

    /// <summary>Reads a property of the request, such as <c>order => order.Customer.City</c>.</summary>
    WorkflowRequestRead<T> From<T>(System.Linq.Expressions.Expression<Func<TRequest, T>> member);

    /// <summary>A value that is fixed when the workflow is published.</summary>
    WorkflowValue<T> Value<T>(T? literal);

    /// <summary>
    /// A value computed when the workflow runs. A JavaScript expression reads a variable as <c>variables.Name</c>, and an argument
    /// as <c>args.name</c>: <c>Expression&lt;bool&gt;("JavaScript", "args.quantity &gt; 10", ("quantity", workflow.From(order => order.Quantity)))</c>.
    /// </summary>
    ExpressionSource<T> Expression<T>(string language, string source, params (string Name, IWorkflowValue Value)[] arguments);

    /// <summary>Ends the workflow with this result.</summary>
    void Return(WorkflowValue<TResult> result);
}

/// <summary>Adds steps that run one after the other: in the workflow itself, in a branch, or in the body of a loop.</summary>
public interface ISequenceBuilder
{
    string ScopeId { get; }

    /// <summary>Declares a variable for this sequence and the sequences inside it. In a loop body it starts again on each pass.</summary>
    Variable<T> Variable<T>(string name, T? initialValue = default);

    void Set<T>(Variable<T> variable, WorkflowValue<T> value);
    void Merge<T>(Variable<T> variable, WorkflowValue<T> mergedValue);
    void Reduce<T>(Variable<T> variable, WorkflowValue<T> reducedValue);

    /// <summary>Ties the run to something in your app, such as an order number, so that events can find it.</summary>
    void SetCorrelationId(WorkflowValue<string> correlationId);

    /// <summary>Names the run, for people who look at the list of runs.</summary>
    void SetInstanceName(WorkflowValue<string> instanceName);

    /// <summary>Sets a named output besides the workflow's result.</summary>
    void SetOutput<T>(string outputKey, WorkflowValue<T> value);

    /// <summary>Ends the workflow without a result.</summary>
    void Finish(string outcomeKey = "Done");

    /// <summary>Ends the workflow with this result, also from within a branch or a loop.</summary>
    void Return<T>(WorkflowValue<T> result);

    void Control(string outcomeKey);

    /// <summary>Adds an activity by its version id. Workflow classes use the generated method of the activity instead, such as <c>WriteLine(...)</c>.</summary>
    ActivityCall<TResult> Add<TActivity, TResult>(
        string activityVersionId,
        Action<IActivityInputBuilder<TActivity>>? inputs = null,
        string? nodeId = null);

    /// <summary>Adds an activity that runs other activities. An activity such as If offers its own method on top of this.</summary>
    ActivityCall<TResult> AddStructured<TActivity, TResult>(
        Func<IActivityStructureBuilder, ActivityNodeStructure> structure,
        Action<IActivityInputBuilder<TActivity>>? inputs = null,
        string? nodeId = null);
}

/// <summary>
/// Authoring-only context supplied by a structured activity extension. The owning activity builds
/// its own persisted structure payload and may request lexical sequence regions for its child slots.
/// </summary>
public interface IActivityStructureBuilder
{
    string NodeId { get; }
    string ScopeId { get; }

    ActivityNode Sequence(
        string regionKey,
        Action<ISequenceBuilder> build,
        string? nodeId = null);

    /// <summary>Reads a variable that the activity itself gives each pass of <paramref name="slot"/>, such as the current item of a loop.</summary>
    WorkflowValue<T> Variable<T>(string name, ISequenceBuilder slot);
}

public interface IActivityInputBuilder<TActivity>
{
    IActivityInputBuilder<TActivity> Set<T>(string inputKey, ActivityArgument<T> argument);
    IActivityInputBuilder<TActivity> From<T>(string inputKey, IWorkflowValue<T> source);
    IActivityInputBuilder<TActivity> Value<T>(string inputKey, T? literal);
}

public sealed class WorkflowRequestSource<TRequest>
{
    public WorkflowRequestRead<T> Member<T>(string memberKey) => new(memberKey, []);
}

public sealed class Variable<T>
{
    internal Variable(string name, VariableReference authoredReference, string declaringScopeId)
    {
        ReferenceKey = authoredReference.ReferenceKey;
        Name = name;
        Value = new VariableRead<T>(authoredReference, declaringScopeId);
    }

    public string ReferenceKey { get; }
    public string Name { get; }
    public VariableRead<T> Value { get; }
}

public sealed record ActivityNodeHandle(string NodeId, string ScopeId);

public sealed record ActivityOutcomeSource(ActivityNodeHandle Node, string OutcomeKey);

public sealed class ActivityCall<TResult>
{
    internal ActivityCall(ActivityNodeHandle node)
    {
        Node = node;
        Result = new ActivityResultSource<TResult>(node.NodeId, "$result", node.ScopeId);
    }

    public ActivityNodeHandle Node { get; }
    public ActivityResultSource<TResult> Result { get; }
    public ActivityResultSource<T> Output<T>(string projectionKey) => new(Node.NodeId, projectionKey, Node.ScopeId);
    public ActivityOutcomeSource Outcome(string outcomeKey) => new(Node, outcomeKey);
}

internal sealed class WorkflowBuilder<TRequest, TResult> : IWorkflowBuilder<TRequest, TResult>
{
    private readonly HashSet<string> _nodeIds = new(StringComparer.Ordinal) { "root" };
    private readonly SequenceBuilder _root;
    private int _nodeOrdinal;
    private bool _returnsResult;

    public WorkflowBuilder() => _root = new SequenceBuilder(this, "root", "root", null, isWorkflowRoot: true);

    public WorkflowRequestSource<TRequest> Request { get; } = new();
    public string ScopeId => _root.ScopeId;
    public ISequenceBuilder Sequence => _root;

    public Variable<T> Variable<T>(string name, T? initialValue = default) => _root.Variable(name, initialValue);

    public WorkflowRequestRead<T> From<T>(System.Linq.Expressions.Expression<Func<TRequest, T>> member)
    {
        ArgumentNullException.ThrowIfNull(member);
        var path = ReadMemberPath(member.Body);
        return new WorkflowRequestRead<T>(StableKey.From(path[0].Name), path.Skip(1).Select(JsonName).ToArray());
    }

    public WorkflowValue<T> Value<T>(T? literal) => new LiteralWorkflowValue<T>(literal);

    public ExpressionSource<T> Expression<T>(string language, string source, params (string Name, IWorkflowValue Value)[] arguments) => new(language, source, arguments);

    public void Set<T>(Variable<T> variable, WorkflowValue<T> value)
        => _root.Set(variable, value);

    public void Merge<T>(Variable<T> variable, WorkflowValue<T> mergedValue)
        => _root.Merge(variable, mergedValue);

    public void Reduce<T>(Variable<T> variable, WorkflowValue<T> reducedValue)
        => _root.Reduce(variable, reducedValue);

    public void SetCorrelationId(WorkflowValue<string> correlationId)
        => _root.SetCorrelationId(correlationId);

    public void SetInstanceName(WorkflowValue<string> instanceName)
        => _root.SetInstanceName(instanceName);

    public void SetOutput<T>(string outputKey, WorkflowValue<T> value)
        => _root.SetOutput(outputKey, value);

    public void Finish(string outcomeKey = "Done")
        => _root.Finish(outcomeKey);

    public void Control(string outcomeKey)
        => _root.Control(outcomeKey);

    public ActivityCall<TActivityResult> Add<TActivity, TActivityResult>(
        string activityVersionId,
        Action<IActivityInputBuilder<TActivity>>? inputs = null,
        string? nodeId = null) => _root.Add<TActivity, TActivityResult>(activityVersionId, inputs, nodeId);

    public ActivityCall<TActivityResult> AddStructured<TActivity, TActivityResult>(
        Func<IActivityStructureBuilder, ActivityNodeStructure> structure,
        Action<IActivityInputBuilder<TActivity>>? inputs = null,
        string? nodeId = null) => _root.AddStructured<TActivity, TActivityResult>(structure, inputs, nodeId);

    public void Return(WorkflowValue<TResult> result)
        => _root.Return(result);

    public void Return<T>(WorkflowValue<T> result)
        => _root.Return(result);

    internal WorkflowDefinitionState BuildState()
    {
        var root = _root.Lower();
        return new WorkflowDefinitionState(_root.Variables.ToArray(), root, WorkflowRequestInputs.Declare(typeof(TRequest)), _returnsResult ? [ResultOutput()] : [], null);
    }

    private static OutputDefinition ResultOutput() => new(
        ICodeFirstWorkflow.ResultOutputName,
        ICodeFirstWorkflow.ResultOutputName,
        TypeReferenceFactory.FromClrType(typeof(TResult), TypeAliasConvention.CanonicalAlias),
        StorageDriverType: null,
        DisplayName: "Result",
        Category: null,
        IsNullable: false);

    private string AllocateNodeId(Type activityType, string? requestedNodeId)
    {
        var ordinal = ++_nodeOrdinal;
        var nodeId = requestedNodeId ?? $"{StableKey.From(activityType.Name)}-{ordinal}";
        if (!_nodeIds.Add(nodeId))
            throw new InvalidOperationException($"Activity node id '{nodeId}' is already used.");
        return nodeId;
    }

    private string AllocateIntrinsicNodeId()
    {
        var ordinal = ++_nodeOrdinal;
        var nodeId = $"intrinsic-{ordinal}";
        if (!_nodeIds.Add(nodeId))
            throw new InvalidOperationException($"Activity node id '{nodeId}' is already used.");
        return nodeId;
    }

    private string AllocateRegionNodeId(string ownerNodeId, string regionKey, string? requestedNodeId)
    {
        var nodeId = requestedNodeId ?? $"{ownerNodeId}-{StableKey.From(regionKey)}";
        if (!_nodeIds.Add(nodeId))
            throw new InvalidOperationException($"Activity node id '{nodeId}' is already used.");
        return nodeId;
    }

    private static MemberInfo[] ReadMemberPath(System.Linq.Expressions.Expression expression)
    {
        var members = new Stack<MemberInfo>();
        while (expression is System.Linq.Expressions.MemberExpression member)
        {
            members.Push(member.Member);
            expression = member.Expression!;
        }

        if (expression is not System.Linq.Expressions.ParameterExpression || members.Count == 0)
            throw new ArgumentException("Select a property of the request, such as order => order.Customer.City. Use an expression to compute a value.");
        return members.ToArray();
    }

    /// <summary>The name a nested property has in the stored request, which is JSON.</summary>
    private static string JsonName(MemberInfo member) =>
        member.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
        ?? Elsa.Serialization.Core.JsonBaseline.Options.PropertyNamingPolicy?.ConvertName(member.Name)
        ?? member.Name;

    private sealed class SequenceBuilder(
        WorkflowBuilder<TRequest, TResult> owner,
        string scopeId,
        string nodeId,
        SequenceBuilder? parent,
        bool isWorkflowRoot = false) : ISequenceBuilder
    {
        private readonly List<ActivityNode> _activities = [];
        private readonly List<VariableDefinition> _variables = [];

        public string ScopeId { get; } = scopeId;
        public string VariableScopeId => isWorkflowRoot ? VariableReference.WorkflowScopeId : ScopeId;
        public IReadOnlyCollection<VariableDefinition> Variables => _variables;

        public Variable<T> Variable<T>(string name, T? initialValue = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (!isWorkflowRoot && nodeId == VariableReference.WorkflowScopeId)
                throw new InvalidOperationException($"Node id '{nodeId}' is reserved for workflow variables and cannot declare local variables.");
            var referenceKey = StableKey.From(name);
            if (_variables.Any(variable => StringComparer.Ordinal.Equals(variable.ReferenceKey, referenceKey)))
                throw new InvalidOperationException($"Variable key '{referenceKey}' is already declared in scope '{ScopeId}'.");

            _variables.Add(new VariableDefinition(
                referenceKey,
                name,
                TypeReferenceFactory.FromClrType(typeof(T), TypeAliasConvention.CanonicalAlias),
                StorageDriverType: null,
                Default: ArgumentValue.FromClr(initialValue, AuthoringExpressionTypes.Literal, typeof(T))));
            var authoredScopeId = isWorkflowRoot ? VariableReference.WorkflowScopeId : nodeId;
            return new Variable<T>(name, new VariableReference(referenceKey, authoredScopeId), VariableScopeId);
        }

        public void Set<T>(Variable<T> variable, WorkflowValue<T> value)
            => AddVariableWriteIntrinsic(AuthoredWorkflowIntrinsicKind.Set, variable, value);

        public void Merge<T>(Variable<T> variable, WorkflowValue<T> mergedValue)
            => AddVariableWriteIntrinsic(AuthoredWorkflowIntrinsicKind.Merge, variable, mergedValue);

        public void Reduce<T>(Variable<T> variable, WorkflowValue<T> reducedValue)
            => AddVariableWriteIntrinsic(AuthoredWorkflowIntrinsicKind.Reduce, variable, reducedValue);

        public void SetCorrelationId(WorkflowValue<string> correlationId)
            => AddValueEffectIntrinsic(AuthoredWorkflowIntrinsicKind.SetCorrelationId, correlationId);

        public void SetInstanceName(WorkflowValue<string> instanceName)
            => AddValueEffectIntrinsic(AuthoredWorkflowIntrinsicKind.SetInstanceName, instanceName);

        public void SetOutput<T>(string outputKey, WorkflowValue<T> value)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(outputKey);
            ArgumentNullException.ThrowIfNull(value);
            EnsureVisible(value);
            AddIntrinsic(
                WorkflowIntrinsicAuthoringIds.SetOutput,
                new AuthoredWorkflowIntrinsic(
                    AuthoredWorkflowIntrinsicKind.SetOutput,
                    TypeReferenceFactory.FromClrType(typeof(T), TypeAliasConvention.CanonicalAlias)),
                [
                    new ArgumentState(WorkflowIntrinsicAuthoringInputKeys.Name, ArgumentValue.FromClr(outputKey, AuthoringExpressionTypes.Literal), null, null, null, null),
                    new ArgumentState(WorkflowIntrinsicAuthoringInputKeys.Value, value.Lower(), null, null, null, null)
                ]);
        }

        public void Finish(string outcomeKey = "Done")
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(outcomeKey);
            AddIntrinsic(
                WorkflowIntrinsicAuthoringIds.Finish,
                new AuthoredWorkflowIntrinsic(AuthoredWorkflowIntrinsicKind.Finish),
                [new ArgumentState(WorkflowIntrinsicAuthoringInputKeys.Outcome, ArgumentValue.FromClr(outcomeKey, AuthoringExpressionTypes.Literal), null, null, null, null)]);
        }

        public void Return<T>(WorkflowValue<T> result)
        {
            ArgumentNullException.ThrowIfNull(result);
            if (!typeof(TResult).IsAssignableFrom(typeof(T)))
                throw new ArgumentException($"The workflow returns '{typeof(TResult)}', not '{typeof(T)}'.", nameof(result));
            // The engine has no Return step: a return is the workflow's result output, and then the end.
            owner._returnsResult = true;
            SetOutput(ICodeFirstWorkflow.ResultOutputName, result);
            Finish();
        }

        public void Control(string outcomeKey)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(outcomeKey);
            AddIntrinsic(
                WorkflowIntrinsicAuthoringIds.Control,
                new AuthoredWorkflowIntrinsic(AuthoredWorkflowIntrinsicKind.Control),
                [new ArgumentState(WorkflowIntrinsicAuthoringInputKeys.Outcome, ArgumentValue.FromClr(outcomeKey, AuthoringExpressionTypes.Literal), null, null, null, null)]);
        }

        public ActivityCall<TActivityResult> Add<TActivity, TActivityResult>(
            string activityVersionId,
            Action<IActivityInputBuilder<TActivity>>? inputs = null,
            string? nodeId = null) => AddCore<TActivity, TActivityResult>(activityVersionId, null, inputs, nodeId);

        public ActivityCall<TActivityResult> AddStructured<TActivity, TActivityResult>(
            Func<IActivityStructureBuilder, ActivityNodeStructure> structure,
            Action<IActivityInputBuilder<TActivity>>? inputs = null,
            string? nodeId = null)
        {
            ArgumentNullException.ThrowIfNull(structure);
            return AddCore<TActivity, TActivityResult>(InstalledActivityVersion.IdOf(typeof(TActivity)), structure, inputs, nodeId);
        }

        public ActivityNode Lower()
        {
            // The workflow declares the root's variables. A second declaration here would be a different variable with the same name.
            IReadOnlyList<VariableDefinition> variables = isWorkflowRoot ? [] : _variables;
            var payload = JsonValueConversion.SerializeToElement(new { activities = _activities, variables });
            return new ActivityNode(
                nodeId,
                InstalledActivityVersion.SequenceId,
                Inputs: [],
                Outputs: [],
                new ActivityNodeStructure("elsa.sequence.structure", "1.0.0", payload));
        }

        public bool ContainsScope(string candidateScopeId)
        {
            var normalized = StringComparer.Ordinal.Equals(candidateScopeId, VariableReference.WorkflowScopeId) ? "root" : candidateScopeId;
            for (var current = this; current is not null; current = current.Parent)
            {
                if (StringComparer.Ordinal.Equals(current.ScopeId, normalized))
                    return true;
            }

            return false;
        }

        private SequenceBuilder? Parent => parent;

        private ActivityCall<TActivityResult> AddCore<TActivity, TActivityResult>(
            string activityVersionId,
            Func<IActivityStructureBuilder, ActivityNodeStructure>? structure,
            Action<IActivityInputBuilder<TActivity>>? inputs,
            string? requestedNodeId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(activityVersionId);
            var nodeId = owner.AllocateNodeId(typeof(TActivity), requestedNodeId);
            var inputBuilder = new ActivityInputBuilder<TActivity>(this);
            inputs?.Invoke(inputBuilder);
            var authoredStructure = structure?.Invoke(new ActivityStructureBuilder(owner, this, nodeId));
            _activities.Add(new ActivityNode(nodeId, activityVersionId, inputBuilder.Build(), [], authoredStructure));
            var handle = new ActivityNodeHandle(nodeId, ScopeId);
            return new ActivityCall<TActivityResult>(handle);
        }

        private void AddVariableWriteIntrinsic<T>(
            AuthoredWorkflowIntrinsicKind kind,
            Variable<T> variable,
            WorkflowValue<T> value)
        {
            ArgumentNullException.ThrowIfNull(variable);
            ArgumentNullException.ThrowIfNull(value);
            EnsureVisible(variable.Value);
            EnsureVisible(value);
            var id = kind switch
            {
                AuthoredWorkflowIntrinsicKind.Set => WorkflowIntrinsicAuthoringIds.Set,
                AuthoredWorkflowIntrinsicKind.Merge => WorkflowIntrinsicAuthoringIds.Merge,
                AuthoredWorkflowIntrinsicKind.Reduce => WorkflowIntrinsicAuthoringIds.Reduce,
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Intrinsic is not a variable write.")
            };
            AddIntrinsic(
                id,
                new AuthoredWorkflowIntrinsic(
                    kind,
                    TypeReferenceFactory.FromClrType(typeof(T), TypeAliasConvention.CanonicalAlias),
                    variable.Value.AuthoredReference),
                [new ArgumentState(WorkflowIntrinsicAuthoringInputKeys.Value, value.Lower(), null, null, null, null)]);
        }

        private void AddValueEffectIntrinsic<T>(AuthoredWorkflowIntrinsicKind kind, WorkflowValue<T> value)
        {
            ArgumentNullException.ThrowIfNull(value);
            EnsureVisible(value);
            var id = kind switch
            {
                AuthoredWorkflowIntrinsicKind.SetCorrelationId => WorkflowIntrinsicAuthoringIds.SetCorrelationId,
                AuthoredWorkflowIntrinsicKind.SetInstanceName => WorkflowIntrinsicAuthoringIds.SetInstanceName,
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Intrinsic is not a single-value workflow effect.")
            };
            AddIntrinsic(
                id,
                new AuthoredWorkflowIntrinsic(
                    kind,
                    TypeReferenceFactory.FromClrType(typeof(T), TypeAliasConvention.CanonicalAlias)),
                [new ArgumentState(WorkflowIntrinsicAuthoringInputKeys.Value, value.Lower(), null, null, null, null)]);
        }

        private void AddIntrinsic(
            string activityVersionId,
            AuthoredWorkflowIntrinsic intrinsic,
            IReadOnlyCollection<ArgumentState> inputs)
        {
            var nodeId = owner.AllocateIntrinsicNodeId();
            _activities.Add(new ActivityNode(nodeId, activityVersionId, inputs, []) { Intrinsic = intrinsic });
        }

        private void EnsureVisible(IWorkflowValue value)
        {
            foreach (var source in value.Scopes.Where(source => !ContainsScope(source.ScopeId)))
            {
                var code = source.Kind == WorkflowValueScopeKind.Variable ? "VF-AUTH-003" : "VF-AUTH-004";
                var noun = source.Kind == WorkflowValueScopeKind.Variable ? "Variable" : "Activity result";
                throw new InvalidOperationException($"{code}: {noun} declared in scope '{source.ScopeId}' is not visible from scope '{ScopeId}'.");
            }
        }

        private sealed class ActivityInputBuilder<TActivity>(SequenceBuilder sequence) : IActivityInputBuilder<TActivity>
        {
            private readonly Dictionary<string, ArgumentState> _inputs = new(StringComparer.Ordinal);

            public IActivityInputBuilder<TActivity> Set<T>(string inputKey, ActivityArgument<T> argument)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(inputKey);
                if (argument.Kind == ActivityArgumentKind.Omitted)
                    return this;
                if (argument.Kind == ActivityArgumentKind.Source)
                    sequence.EnsureVisible(argument.Source!);
                return Add(inputKey, argument.Lower(inputKey, FindInput(inputKey)), argument.Conversion);
            }

            public IActivityInputBuilder<TActivity> From<T>(string inputKey, IWorkflowValue<T> source)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(inputKey);
                ArgumentNullException.ThrowIfNull(source);
                sequence.EnsureVisible(source);
                return Add(inputKey, source.Lower(FindInput(inputKey)));
            }

            private static PropertyInfo? FindInput(string inputKey)
            {
                var properties = typeof(TActivity).GetProperties(BindingFlags.Public | BindingFlags.Instance);
                return properties.FirstOrDefault(property =>
                    property.SetMethod is { IsPublic: true } &&
                    property.GetCustomAttribute<RegisteredActivityInputAttribute>(inherit: true) is { } registered &&
                    (registered.Key ?? property.Name) == inputKey)
                    ?? properties.FirstOrDefault(property =>
                        property.GetCustomAttribute<ActivityInputAttribute>(inherit: true) is { } legacy &&
                        (legacy.Key ?? property.Name) == inputKey);
            }

            private ActivityInputBuilder<TActivity> Add(string inputKey, ArgumentValue value, AuthoredValueConversionRequest? conversion = null)
            {
                _inputs[inputKey] = new ArgumentState(inputKey, value, null, null, null, null, conversion);
                return this;
            }

            public IActivityInputBuilder<TActivity> Value<T>(string inputKey, T? literal) => Set(inputKey, ActivityArgument.Value(literal));

            public IReadOnlyCollection<ArgumentState> Build() => _inputs.Values.OrderBy(input => input.ReferenceKey, StringComparer.Ordinal).ToArray();
        }
    }

    private sealed class ActivityStructureBuilder(
        WorkflowBuilder<TRequest, TResult> owner,
        SequenceBuilder parent,
        string nodeId) : IActivityStructureBuilder
    {
        public string NodeId => nodeId;
        public string ScopeId => parent.ScopeId;

        public ActivityNode Sequence(
            string regionKey,
            Action<ISequenceBuilder> build,
            string? requestedNodeId = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(regionKey);
            ArgumentNullException.ThrowIfNull(build);
            var regionNodeId = owner.AllocateRegionNodeId(nodeId, regionKey, requestedNodeId);
            var regionScopeId = $"{parent.ScopeId}/{nodeId}:{StableKey.From(regionKey)}";
            var region = new SequenceBuilder(owner, regionScopeId, regionNodeId, parent);
            build(region);
            return region.Lower();
        }

        public WorkflowValue<T> Variable<T>(string name, ISequenceBuilder slot) =>
            new VariableRead<T>(new VariableReference(name, nodeId), slot.ScopeId);
    }
}

internal static class WorkflowIntrinsicAuthoringIds
{
    public const string Set = "elsa.intrinsic.set@1";
    public const string Merge = "elsa.intrinsic.merge@1";
    public const string Reduce = "elsa.intrinsic.reduce@1";
    public const string Control = "elsa.intrinsic.control@1";
    public const string SetCorrelationId = "elsa.intrinsic.set-correlation-id@1";
    public const string SetInstanceName = "elsa.intrinsic.set-instance-name@1";
    public const string SetOutput = "elsa.intrinsic.set-output@1";
    public const string Finish = "elsa.intrinsic.finish@1";
}

internal static class WorkflowIntrinsicAuthoringInputKeys
{
    public const string Value = "value";
    public const string Outcome = "outcome";
    public const string Name = "name";
}
