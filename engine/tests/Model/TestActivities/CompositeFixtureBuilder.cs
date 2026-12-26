using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting.TestSupport;
using Elsa.Workflows.Runtime.Graph.Internal.Policies;
using Shipped = Elsa.Workflows.Engine.Hosting.TestSupport.Compiled.Types;

namespace Elsa.Workflows.Engine.Model;

/// <summary>What a flowchart node is besides its activity: one of the gateways of the shipped Flowchart.</summary>
public enum Gateway { Decision, ParallelFork, ParallelJoin, InclusiveFork, InclusiveJoin, FirstWins, Merge }

/// <summary>A flowchart connection from a source's outcome to a target.</summary>
public sealed record Connection(string Source, string Target, string Outcome = "Done");

/// <summary>One case of a Switch: its label, and the condition that selects it. Without one, the Switch's value does.</summary>
public sealed record SwitchCase(string Label, Binding? Condition = null);

/// <summary>
/// Nodes that run the shipped containers. Each one is compiled and mapped as a published container is, with placeholders
/// for its children, which are then replaced by the nodes of the check.
/// </summary>
public static partial class TestWf
{
    public static Node Sequence(string id, params Node[] children) =>
        Container(id, Shipped.Sequence, new { activities = Ids(children) }, [.. children.Select(child => ("Sequence.Activities", child))]);

    public static Node If(string id, Binding condition, Node? then = null, Node? @else = null) =>
        Container(id, Shipped.If, new { then = then?.Id, @else = @else?.Id }, Filled(("If.Then", then), ("If.Else", @else)), ("Condition", condition));

    public static Node Parallel(string id, int? threshold, params Node[] branches) =>
        Container(id, Shipped.Parallel, new { branches = branches.Select(branch => new { name = branch.Id, activity = branch.Id }), threshold },
            [.. branches.Select(branch => ($"Parallel.Branch[{branch.Id}]", branch))]);

    public static Node Switch(string id, Binding? value, params (SwitchCase Case, Node? Branch)[] cases) => Switch(id, value, null, cases);

    public static Node Switch(string id, Binding? value, Node? @default, params (SwitchCase Case, Node? Branch)[] cases) =>
        Switch(id, value, @default, "MatchFirst", cases);

    /// <summary>A Switch that runs every case that matches.</summary>
    public static Node SwitchAny(string id, Binding? value, params (SwitchCase Case, Node? Branch)[] cases) => SwitchAny(id, value, null, cases);

    public static Node SwitchAny(string id, Binding? value, Node? @default, params (SwitchCase Case, Node? Branch)[] cases) =>
        Switch(id, value, @default, "MatchAny", cases);

    public static SwitchCase Case(string label, Binding? condition = null) => new(label, condition);

    public static Node For(string id, Binding start, Binding end, Node body, Binding? step = null, bool endInclusive = false) =>
        Loop(id, Shipped.For, body, [("Start", start), ("End", end), ("EndInclusive", endInclusive), .. step is null ? Array.Empty<(string, Binding)>() : [("Step", step)]]);

    public static Node Do(string id, Binding condition, Node body) => Loop(id, Shipped.Do, body, ("Condition", condition));

    public static Node ForEach(string id, Binding items, Node body) => Loop(id, Shipped.ForEach, body, ("Collection", items));

    public static Node While(string id, Binding condition, Node body) => Loop(id, Shipped.While, body, ("Condition", condition));

    public static Node Complete(string id, Binding outcome) => Node<Complete>(id, ("Outcome", outcome));

    public static Node Flowchart(string id, Node[] nodes, Connection[] connections, params (string Node, Gateway Kind)[] gateways) =>
        Container(id, Shipped.Flowchart, new
        {
            connections = connections.Select(connection => new
            {
                source = new { nodeId = connection.Source, port = connection.Outcome }, target = new { nodeId = connection.Target }
            }),
            nodeMetadata = gateways.ToDictionary(gateway => gateway.Node, gateway => new { policyKind = PolicyOf(gateway.Kind) })
        }, [.. nodes.Select(node => ("Flowchart.Activities", node))]);

    /// <summary>A container of the check's own, which holds its children in the slot "Items".</summary>
    public static Node Container<TActivity>(string id, params Node[] children) where TActivity : Elsa.Activities.CompositeActivity
    {
        var registration = Compiled.ContainerOf<TActivity>();
        return Container(id, registration.Descriptor.Type, null, [.. children.Select(child => ("Items", child))], [], registration);
    }

    private static Node Switch(string id, Binding? value, Node? @default, string mode, (SwitchCase Case, Node? Branch)[] cases) =>
        Container(id, Shipped.Switch, new
            {
                cases = cases.Select(item => new
                {
                    match = item.Case.Label, activity = item.Branch?.Id, conditionInputKey = item.Case.Condition is null ? null : ConditionKey(item.Case.Label)
                }),
                @default = @default?.Id, mode
            },
            Filled([.. cases.Select(item => ($"Switch.Case[{item.Case.Label}]", item.Branch)), ("Switch.Default", @default)]),
            [.. value is null ? Array.Empty<(string, Binding)>() : [("Value", value)],
             .. cases.Where(item => item.Case.Condition is not null).Select(item => (ConditionKey(item.Case.Label), item.Case.Condition!))]);

    private static Node Loop(string id, string type, Node body, params (string Input, Binding Value)[] inputs) =>
        Container(id, type, new { body = body.Id }, [($"{type["Elsa.".Length..]}.Body", body)], inputs);

    private static Node Container(string id, string type, object structure, (string Slot, Node Child)[] children, params (string Input, Binding Value)[] inputs) =>
        Container(id, type, Compiled.Structure($"{type.ToLowerInvariant()}.structure", structure, type == Shipped.Switch ? "2.0.0" : "1.0.0"), children, inputs);

    private static Node Container(string id, string type, ExecutableActivityStructure? structure, (string Slot, Node Child)[] children,
        (string Input, Binding Value)[] inputs, params Elsa.Activities.ActivityRegistration[] additional)
    {
        var slots = children.GroupBy(child => child.Slot, child => Placeholder(child.Child), StringComparer.Ordinal)
            .Select(slot => Compiled.Slot(slot.Key, [.. slot])).ToArray();
        var source = Compiled.Node(id, type, [.. inputs.Select(input => Compiled.Literal(input.Input, null))],
            structure, slots);
        var node = Compiled.MapShipped(Compiled.Executable(source), null, additional).Root;

        var nodes = children.ToDictionary(child => child.Child.Id, child => child.Child.In(child.Slot), StringComparer.Ordinal);
        for (var i = 0; i < node.Children.Count; i++) node.Children[i] = nodes[node.Children[i].Id];
        node.CompositeStartChildren = Check(node.CompositeStartChildren);
        node.CompositeDirectStarts = Check(node.CompositeDirectStarts);
        node.CompositeScheduledStartPaths = Check(node.CompositeScheduledStartPaths);
        node.Inputs.Clear();
        return Bind(node, inputs);

        List<Node> Check(IReadOnlyList<Node> placeholders) => [.. placeholders.Select(placeholder => nodes[placeholder.Id])];
    }

    // A Flowchart asks only whether an entry can start a run of its own, which each shipped trigger does.
    private static ExecutableNode Placeholder(Node child) => child.Runs<HttpEndpoint>() || child.Runs<Timer>() || child.Runs<Cron>()
        ? Compiled.Node(child.Id, Shipped.Timer, [Compiled.Literal("Interval", "PT1M", "String")])
        : Compiled.Node(child.Id, Shipped.Break);

    private static IEnumerable<string> Ids(Node[] nodes) => nodes.Select(node => node.Id);

    private static (string Slot, Node Child)[] Filled(params (string Slot, Node? Child)[] slots) =>
        [.. slots.Where(slot => slot.Child is not null).Select(slot => (slot.Slot, slot.Child!))];

    private static string ConditionKey(string label) => $"Case:{label}:Condition";

    private static string PolicyOf(Gateway gateway) => gateway switch
    {
        Gateway.Decision => FlowchartPolicyKinds.Decision,
        Gateway.ParallelFork => FlowchartPolicyKinds.ParallelFork,
        Gateway.ParallelJoin => FlowchartPolicyKinds.ParallelJoin,
        Gateway.InclusiveFork => FlowchartPolicyKinds.InclusiveFork,
        Gateway.InclusiveJoin => FlowchartPolicyKinds.InclusiveJoin,
        Gateway.FirstWins => FlowchartPolicyKinds.FirstWins,
        Gateway.Merge => FlowchartPolicyKinds.Merge,
        _ => throw new ArgumentOutOfRangeException(nameof(gateway), gateway, null),
    };
}
