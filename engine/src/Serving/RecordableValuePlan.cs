using Elsa.Activities;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Native = Elsa.Workflows.Engine.Model;
using Registration = Elsa.Activities.ActivityRegistration;

namespace Elsa.Workflows.Engine.Serving;

/// <summary>
/// Works out which values a run of a mapped workflow can record, and which of them it withholds.
/// </summary>
/// <remarks>
/// A value is withheld where its declaration protects it: a credential or sensitive input, or a protected output. A recorded
/// copy of it elsewhere would give it away, so the rule follows the workflow's data flow both ways. First back, from a
/// protected input to the variables, inputs and outputs that its value came from, because an author cannot mark a
/// variable as sensitive. Then forward, into everything that reads a withheld value. Both ways pass through an expression,
/// a script, and an activity that declares that it echoes the input. They stop at any other activity: it answers for its
/// own outputs, and is not taken to repeat its protected inputs in them. The run's outputs, correlation id and name are not
/// its own, so an activity that can set those is treated as a script there.
/// A value that is kept in memory or by a host's storage driver is withheld too, because a record would copy it to the
/// database. That rule covers the steps that read or write the value itself. What a step makes of it is recorded.
/// </remarks>
internal sealed class RecordableValuePlan
{
    private const string WholeResult = "";
    private static readonly string NoResult = TypeAliasConvention.CanonicalAlias(typeof(ActivityUnit));
    // The engine keeps a variable that is itself named "output" under "@output", so these names differ from that one.
    private const string WorkflowOutput = "@outputs";
    private const string CorrelationId = "@correlation-id";
    private const string InstanceName = "@instance-name";

    // What a script, or an activity that declares it, can read and write of the run beside its variables. The plan takes it to use them all.
    private static readonly string[] WorkflowState = [WorkflowOutput, CorrelationId, InstanceName];

    private readonly WorkflowExecutable _executable;
    private readonly Native.Workflow _workflow;
    private readonly IReadOnlyDictionary<string, Registration>? _registrations;
    private readonly Func<string, IEnumerable<string>> _iterationVariables;

    // A variable is known by the reusable activity whose body declares it, or by "" for the workflow, and its name there.
    private readonly HashSet<(string Body, string Name)> _variables = [];
    private readonly HashSet<(string Node, string Key)> _inputs = [];
    private readonly HashSet<(string Node, string Path)> _results = [];
    private bool _changed;

    private RecordableValuePlan(WorkflowExecutable executable, Native.Workflow workflow,
        IReadOnlyDictionary<string, Registration>? registrations, Func<string, IEnumerable<string>> iterationVariables) =>
        (_executable, _workflow, _registrations, _iterationVariables) = (executable, workflow, registrations, iterationVariables);

    /// <param name="registrations">The installed registration of each activity node.</param>
    /// <param name="variableName">The name the engine keeps a workflow variable under.</param>
    /// <param name="iterationVariables">The engine's names of the variables a loop gives its body.</param>
    internal static Native.RecordableValues Create(WorkflowExecutable executable, Native.Workflow workflow,
        IReadOnlyDictionary<string, Registration>? registrations, Func<string, string> variableName,
        Func<string, IEnumerable<string>> iterationVariables)
    {
        var plan = new RecordableValuePlan(executable, workflow, registrations, iterationVariables);
        foreach (var variable in executable.WorkflowVariables)
            if (variable.Policy.HidesValue() || variable.InitialBinding is { } initial && NativeExecutableMapper.RequiresProtectedValue(initial))
                plan.WithholdVariable("", variableName(variable.Name));
        foreach (var input in executable.InputContract?.Inputs.Where(input => input.IsSensitive) ?? [])
            plan.WithholdVariable("", MemberOf(NativeExecutableMapper.InputVariable, input.Name));
        foreach (var node in workflow.Nodes.Values) plan.WithholdDeclared(node);
        plan.UntilSettled(plan.FollowBack);
        plan.UntilSettled(plan.FollowForward);
        var sensitiveVariables = executable.WorkflowVariables.Select(variable => variableName(variable.Name))
            .Where(variable => plan.IsVariableWithheld("", variable)).ToHashSet(StringComparer.Ordinal);
        var sensitiveInputs = (executable.InputContract?.Inputs ?? []).Select(input => input.Name)
            .Where(input => plan.IsVariableWithheld("", MemberOf(NativeExecutableMapper.InputVariable, input))).ToHashSet(StringComparer.Ordinal);
        var sensitiveOutputs = workflow.Nodes.Values
            .Where(node => executable.NodesById[node.Id].IntrinsicKind == WorkflowIntrinsicKind.SetOutput && plan.BodyOf(node).Length == 0)
            .Select(TargetOf).Where(plan.IsOutputWithheld).ToHashSet(StringComparer.Ordinal);
        var everyOutputSensitive = plan.IsVariableWithheld("", WorkflowOutput);
        // Last, because such a value is not a secret: it does not spread along the data flow.
        plan.WithholdKeptElsewhere();

        return new(
            workflow.Nodes.Values.ToDictionary(node => node.Id, plan.Step, StringComparer.Ordinal),
            executable.WorkflowVariables.ToDictionary(variable => variableName(variable.Name), variable =>
                new Native.RecordableValue(variable.VariableKey, variableName(variable.Name), plan.IsVariableWithheld("", variableName(variable.Name))), StringComparer.Ordinal),
            sensitiveVariables, sensitiveInputs, sensitiveOutputs, everyOutputSensitive);
    }

    private void UntilSettled(Action<Native.Node> follow)
    {
        do
        {
            _changed = false;
            foreach (var node in _workflow.Nodes.Values) follow(node);
        } while (_changed);
    }

    private Native.RecordableStep Step(Native.Node node)
    {
        var inputs = InputKeys(node).Select(key => new Native.RecordableValue(key, InputName(node, key), IsInputWithheld(node, key)));
        inputs = inputs.Concat(DefaultInputs(node).Select(key => new Native.RecordableValue(key, key, IsVariableWithheld(node.Id, key))));
        var outputs = Outputs(node).Select(output => new Native.RecordableValue(output.Key, output.Path, IsResultWithheld(node.Id, output.Path)));
        return new([.. inputs.OrderBy(input => input.Key, StringComparer.Ordinal)], [.. outputs.OrderBy(output => output.Key, StringComparer.Ordinal)]);
    }

    // A Set Output's name says which output it sets. It is no value of the run.
    private IEnumerable<string> InputKeys(Native.Node node) => _executable.NodesById[node.Id] is var source && source.IntrinsicKind is null
        ? source.InputBindings.Keys
        : source.InputBindings.Keys.Where(key => key != WorkflowIntrinsicInputKeys.Name);

    // The inputs of a reusable activity that this step leaves to the activity's own default.
    private static IEnumerable<string> DefaultInputs(Native.Node node) =>
        node.Graph?.Inputs.Where(input => input.Default is not null && !node.Inputs.ContainsKey(input.Name)).Select(input => input.Name) ?? [];

    // The variable or output that a Set or a Set Output writes.
    private static string TargetOf(Native.Node node) => ((Native.LiteralBinding)node.Inputs["Name"]).Value!.GetValue<string>();

    // An intrinsic binds its authored inputs to its own properties: "value" to Value, "outcome" to Outcome.
    private static string InputName(Native.Node node, string key) =>
        node.Inputs.Keys.FirstOrDefault(name => string.Equals(name, key, StringComparison.OrdinalIgnoreCase)) ?? key;

    private IEnumerable<(string Key, string Path)> Outputs(Native.Node node)
    {
        if (node.Graph is { } graph) return graph.Outputs.Select(output => (output.Name, output.Name));
        var descriptor = _registrations?.GetValueOrDefault(node.Id)?.Descriptor;
        var (outputs, type) = _executable.NodesById[node.Id].ActivityContract?.Result is { } result
            ? (result.Projections.Values.Select(projection => (projection.Key, ResultPath(projection.Path))), result.Type.Alias)
            : (descriptor?.Outputs.Select(output => (output.Key, ResultPath(output.Path))) ?? [], descriptor?.Result?.Type);
        // An activity can return one value without naming an output for it.
        return outputs.Any() || type is null || type == NoResult ? outputs : [("result", WholeResult)];
    }

    private static string ResultPath(string? path) => path is null or "$" ? WholeResult : path;

    // ---- what the declarations protect ----

    private void WithholdDeclared(Native.Node node)
    {
        if (_executable.NodesById[node.Id].ActivityContract?.Result is { } result)
        {
            if (result.Policy.HidesValue()) WithholdResult(node.Id, WholeResult);
            foreach (var projection in result.Projections.Values.Where(projection => projection.Policy.HidesValue()))
                WithholdResult(node.Id, ResultPath(projection.Path));
        }

        // An author can mark one output of a step. A reusable activity's contract is its publisher's, so the mark is on the capture.
        var captures = _executable.NodesById[node.Id].OutputCaptures;
        foreach (var output in Outputs(node).Where(output => captures.GetValueOrDefault(output.Key)?.Metadata.ContainsKey(RuntimeMetadataKeys.IsSensitive) == true))
            WithholdResult(node.Id, output.Path);

        foreach (var key in InputKeys(node).Where(key => IsInputProtected(node, key))) WithholdInput(node, key);
        foreach (var key in DefaultInputs(node).Where(key => IsDeclaredProtected(node, key))) WithholdVariable(node.Id, key);
    }

    private bool IsInputProtected(Native.Node node, string key) =>
        node.Hosted?.Secrets?.ContainsKey(key) == true ||
        NativeExecutableMapper.RequiresProtectedValue(_executable.NodesById[node.Id].InputBindings[key]) ||
        IsDeclaredProtected(node, key);

    private bool IsDeclaredProtected(Native.Node node, string key) =>
        _executable.NodesById[node.Id].ActivityContract?.Inputs.GetValueOrDefault(key) is { } input && (input.IsCredential || input.Policy.HidesValue()) ||
        _registrations?.GetValueOrDefault(node.Id)?.Descriptor.Inputs.Any(declared => declared.Key == key && (declared.IsCredential || declared.IsSensitive)) == true;

    // ---- what the run's own state does not keep ----

    private void WithholdKeptElsewhere()
    {
        foreach (var variable in _workflow.VariableStorage.Keys) WithholdVariable("", variable);
        foreach (var input in _workflow.StoredInputs.Keys) WithholdVariable("", MemberOf(NativeExecutableMapper.InputVariable, input));
        foreach (var node in _workflow.Nodes.Values)
        {
            foreach (var path in node.ResultStorage.Keys) WithholdResult(node.Id, path);
            foreach (var (variable, _) in node.CompositeVariables?.Where(variable => variable.Value.Storage is not null) ?? []) WithholdVariable(BodyOf(node), variable);
            foreach (var variable in node.Graph?.Variables.Where(variable => variable.Storage is not null) ?? []) WithholdVariable(node.Id, variable.Name);
            foreach (var input in node.Graph?.Inputs.Where(input => input.Storage is not null) ?? [])
            {
                WithholdVariable(node.Id, input.Name);
                _inputs.Add((node.Id, input.Name));
            }
        }

        foreach (var node in _workflow.Nodes.Values.Where(WritesKeptElsewhere))
            foreach (var key in InputKeys(node)) _inputs.Add((node.Id, key));
    }

    private bool WritesKeptElsewhere(Native.Node node) => _executable.NodesById[node.Id].IntrinsicKind switch
    {
        WorkflowIntrinsicKind.Set => IsVariableWithheld(BodyOf(node), TargetOf(node)),
        WorkflowIntrinsicKind.SetOutput => BodyOf(node) is { Length: > 0 } body ? IsResultWithheld(body, TargetOf(node)) : _workflow.OutputStorage.ContainsKey(TargetOf(node)),
        _ => false
    };

    // ---- back, to what a protected value was copied from ----

    private void FollowBack(Native.Node node)
    {
        var body = BodyOf(node);
        foreach (var (variable, path) in node.Captures)
            if (IsVariableWithheld(body, variable)) WithholdResult(node.Id, path);

        var copied = _executable.NodesById[node.Id].IntrinsicKind switch
        {
            WorkflowIntrinsicKind.Set => IsVariableWithheld(body, TargetOf(node)),
            WorkflowIntrinsicKind.SetOutput => body.Length > 0 ? IsResultWithheld(body, TargetOf(node)) : IsOutputWithheld(TargetOf(node)),
            WorkflowIntrinsicKind.SetCorrelationId => IsVariableWithheld("", CorrelationId),
            WorkflowIntrinsicKind.SetInstanceName => IsVariableWithheld("", InstanceName),
            // A loop gives its body the items of one of its inputs.
            null when node.Type == typeof(Native.HostedComposite) => _iterationVariables(node.Id).Any(variable => IsVariableWithheld(body, variable)),
            null => UsesWithheldState(node) || node.Hosted?.UsesScripts == true && SuppliesWithheld(node, body),
            _ => false
        };
        if (copied)
        {
            foreach (var key in InputKeys(node)) WithholdInput(node, key);
            foreach (var read in node.Script?.Variables ?? [])
                if (read.Variable is { } variable) WithholdVariable(body, variable);
            if (AccessesWorkflowState(node)) WithholdWorkflowState();
        }
        else if (IsResultWithheld(node.Id, WholeResult))
            foreach (var key in InputKeys(node).Where(key => IsEchoed(node, key))) WithholdInput(node, key);

        if (node.Graph is not { } graph) return;
        foreach (var input in graph.Inputs.Where(input => IsVariableWithheld(node.Id, input.Name)))
            if (node.Inputs.ContainsKey(input.Name)) WithholdInput(node, input.Name);
            else if (input.Default is { } fallback) WithholdSource(fallback, node.Id);
        foreach (var variable in graph.Variables)
            if (variable.Value is { } initial && IsVariableWithheld(node.Id, variable.Name)) WithholdSource(initial, node.Id);
        foreach (var output in graph.Outputs)
            if (output.Value is { } mapping && IsResultWithheld(node.Id, output.Name)) WithholdSource(mapping, node.Id);
    }

    // Whether a script returned a withheld value, or may have written one.
    private bool SuppliesWithheld(Native.Node node, string body) =>
        IsResultWithheld(node.Id, WholeResult) || WrittenBy(node.Script).Any(variable => IsVariableWithheld(body, variable));

    private void WithholdInput(Native.Node node, string key)
    {
        if (!_inputs.Add((node.Id, key))) return;
        _changed = true;
        if (node.Inputs.TryGetValue(InputName(node, key), out var binding)) WithholdSource(binding, BodyOf(node));
    }

    private void WithholdSource(Native.Binding binding, string body)
    {
        switch (binding)
        {
            case Native.VariableBinding variable:
                WithholdVariable(body, NameOf(variable));
                break;
            case Native.ResultBinding result:
                WithholdResult(result.Node, PathOf(result));
                break;
            case Native.SegmentedResultBinding result:
                WithholdResult(result.Node, string.Join('.', result.Segments));
                break;
            case Native.ConvertedBinding converted:
                WithholdSource(converted.Source, body);
                break;
            case Native.HostExpressionBinding expression:
                foreach (var parameter in expression.Parameters) WithholdSource(parameter.Value, body);
                foreach (var read in expression.VariableReads ?? [])
                    if (read.Variable is { } name) WithholdVariable(body, name);
                break;
            case Native.InstanceBinding { Field: Native.InstanceField.CorrelationId }:
                WithholdVariable("", CorrelationId);
                break;
        }
    }

    // ---- forward, into what reads a withheld value ----

    private void FollowForward(Native.Node node)
    {
        var body = BodyOf(node);
        var readsWithheld = InputKeys(node).Any(key => IsInputWithheld(node, key));
        switch (_executable.NodesById[node.Id].IntrinsicKind)
        {
            case WorkflowIntrinsicKind.Set when readsWithheld:
                WithholdVariable(body, TargetOf(node));
                break;
            case WorkflowIntrinsicKind.SetOutput when readsWithheld:
                WithholdOutput(body, TargetOf(node));
                break;
            case WorkflowIntrinsicKind.SetCorrelationId when readsWithheld:
                WithholdVariable("", CorrelationId);
                break;
            case WorkflowIntrinsicKind.SetInstanceName when readsWithheld:
                WithholdVariable("", InstanceName);
                break;
        }

        if (node.Graph is { } graph) FollowIntoBody(node, graph);
        else if (node.Hosted?.UsesScripts == true) FollowScript(node, body, readsWithheld);
        else if (node.Type == typeof(Native.HostedComposite) && readsWithheld)
        {
            foreach (var variable in _iterationVariables(node.Id)) WithholdVariable(body, variable);
            WithholdResult(node.Id, WholeResult);
        }
        else if (InputKeys(node).Any(key => IsEchoed(node, key) && IsInputWithheld(node, key))) WithholdResult(node.Id, WholeResult);

        if (AccessesWorkflowState(node) && (readsWithheld || UsesWithheldState(node))) WithholdWorkflowState();
        foreach (var (variable, path) in node.Captures)
            if (IsResultWithheld(node.Id, path)) WithholdVariable(body, variable);
    }

    private void FollowIntoBody(Native.Node node, Native.GraphBoundary graph)
    {
        foreach (var input in graph.Inputs)
            if (node.Inputs.ContainsKey(input.Name) ? IsInputWithheld(node, input.Name) : input.Default is { } fallback && IsWithheld(fallback, node.Id))
                WithholdVariable(node.Id, input.Name);
        foreach (var variable in graph.Variables)
            if (variable.Value is { } initial && IsWithheld(initial, node.Id)) WithholdVariable(node.Id, variable.Name);
        foreach (var output in graph.Outputs)
            if (output.Value is { } mapping && IsWithheld(mapping, node.Id)) WithholdResult(node.Id, output.Name);
    }

    // A script can compute anything from what it reads, so all that it returns and writes is withheld when it reads one withheld value.
    private void FollowScript(Native.Node node, string body, bool readsWithheld)
    {
        var access = node.Script;
        if (!readsWithheld && access?.Variables.Any(read => read.Variable is { } variable && IsVariableWithheld(body, variable)) != true &&
            !UsesWithheldState(node))
            return;

        WithholdResult(node.Id, WholeResult);
        if (access is null) return;
        foreach (var variable in WrittenBy(access)) WithholdVariable(body, variable);
        if (access.WorkflowState) WithholdWorkflowState();
    }

    private static bool AccessesWorkflowState(Native.Node node) => node.Script?.WorkflowState == true || node.Hosted?.AccessesWorkflowState == true;

    private bool UsesWithheldState(Native.Node node) =>
        AccessesWorkflowState(node) && WorkflowState.Any(state => _variables.Any(variable => variable.Body.Length == 0 && Contains(state, variable.Name)));

    private void WithholdWorkflowState()
    {
        foreach (var state in WorkflowState) WithholdVariable("", state);
    }

    private static IEnumerable<string> WrittenBy(Native.ScriptAccess? access) =>
        from read in access?.Variables ?? []
        where read.Variable is not null && !access!.ReadOnly.Contains(read.Name, StringComparer.Ordinal) && access.WriteTargets?.Contains(read.Variable) != false
        select read.Variable;

    private bool IsEchoed(Native.Node node, string key) =>
        _registrations?.GetValueOrDefault(node.Id)?.Descriptor.Inputs.Any(input => input.Key == key && input.SecretBindingRefusal == SecretBindingRefusalReason.EchoedToOutput) == true;

    private bool IsInputWithheld(Native.Node node, string key) =>
        _inputs.Contains((node.Id, key)) || node.Inputs.TryGetValue(InputName(node, key), out var binding) && IsWithheld(binding, BodyOf(node));

    private bool IsWithheld(Native.Binding binding, string body) => binding switch
    {
        Native.VariableBinding variable => IsVariableWithheld(body, NameOf(variable)),
        Native.ResultBinding result => IsResultWithheld(result.Node, PathOf(result)),
        Native.SegmentedResultBinding result => IsResultWithheld(result.Node, string.Join('.', result.Segments)),
        Native.ConvertedBinding converted => IsWithheld(converted.Source, body),
        Native.HostExpressionBinding expression => expression.Parameters.Any(parameter => IsWithheld(parameter.Value, body)) ||
            expression.VariableReads?.Any(read => read.Variable is { } variable && IsVariableWithheld(body, variable)) == true,
        Native.InstanceBinding { Field: Native.InstanceField.CorrelationId } => IsVariableWithheld("", CorrelationId),
        _ => false
    };

    // The body a node reads its variables in: the nearest reusable activity around it, or the workflow.
    private string BodyOf(Native.Node node)
    {
        for (var parent = _workflow.Parents.GetValueOrDefault(node.Id); parent is not null; parent = _workflow.Parents.GetValueOrDefault(parent.Id))
            if (parent.Graph is not null) return parent.Id;
        return "";
    }

    // Every run input is a member of one engine variable. Withholding one input leaves the others readable.
    private static string NameOf(Native.VariableBinding variable) => variable.Path is { } member ? MemberOf(variable.Name, member) : variable.Name;

    private static string MemberOf(string variable, string member) => $"{variable}.{member}";

    private static string PathOf(Native.ResultBinding result) =>
        string.Join('.', new[] { result.Path, result.Member?.Path }.Where(part => !string.IsNullOrEmpty(part)));

    private bool IsVariableWithheld(string body, string name) => _variables.Contains((body, name));

    // A step sets one output. A script can set any of them.
    private bool IsOutputWithheld(string name) => IsVariableWithheld("", WorkflowOutput) || IsVariableWithheld("", MemberOf(WorkflowOutput, name));

    // A part of a withheld result is withheld, and so is a result with a withheld part.
    private bool IsResultWithheld(string node, string path) => _results.Any(result => result.Node == node && (Contains(result.Path, path) || Contains(path, result.Path)));

    private static bool Contains(string path, string member) =>
        path.Length == 0 || path == member || member.StartsWith(path + ".", StringComparison.Ordinal);

    private void WithholdOutput(string body, string name)
    {
        if (body.Length == 0) WithholdVariable("", MemberOf(WorkflowOutput, name));
        else WithholdResult(body, name);
    }

    private void WithholdVariable(string body, string name) => _changed |= _variables.Add((body, name));
    private void WithholdResult(string node, string path) => _changed |= _results.Add((node, path));
}
