namespace Kernel.Native;

public static partial class TestWf
{
    public static Node Sequence(string id, params Node[] children) => Wf.Node<Sequence>(id).With(children);

    public static Node If(string id, Binding condition, Node? then = null, Node? @else = null)
    {
        var node = Wf.Node<If>(id, ("Condition", condition));
        if (then is not null) node.Children.Add(then.In("Then"));
        if (@else is not null) node.Children.Add(@else.In("Else"));
        return node;
    }

    public static Node Parallel(string id, int? threshold, params Node[] branches) =>
        (threshold is { } t ? Wf.Node<Parallel>(id, ("Threshold", t)) : Wf.Node<Parallel>(id)).With(branches);

    public static Node Switch(string id, Binding? value, params (SwitchCase Case, Node? Branch)[] cases) => Switch(id, value, null, cases);

    public static Node Switch(string id, Binding? value, Node? @default, params (SwitchCase Case, Node? Branch)[] cases)
    {
        var node = value is null ? Wf.Node<Switch>(id) : Wf.Node<Switch>(id, ("Value", value));
        foreach (var (@case, branch) in cases)
        {
            node.Cases.Add(@case);
            if (branch is not null) node.Children.Add(branch.In(Native.Switch.CaseSlot(@case.Label)));
        }
        if (@default is not null) node.Children.Add(@default.In(Native.Switch.DefaultSlot));
        return node;
    }

    public static SwitchCase Case(string label, Binding? condition = null) => new(label, condition);

    public static Node For(string id, Binding start, Binding end, Node body, Binding? step = null, bool endInclusive = false)
    {
        var node = Wf.Node<For>(id, ("Start", start), ("End", end), ("EndInclusive", endInclusive));
        if (step is not null) node.Inputs["Step"] = step;
        return node.With(body);
    }

    public static Node Do(string id, Binding condition, Node body) => Wf.Node<Do>(id, ("Condition", condition)).With(body);

    public static Node ForEach(string id, Binding items, Node body) => Wf.Node<ForEach>(id, ("Items", items)).With(body);

    public static Node While(string id, Binding condition, Node body) => Wf.Node<While>(id, ("Condition", condition)).With(body);

    public static Node Complete(string id, Binding outcome) => Wf.Node<Complete>(id, ("Outcome", outcome));

    public static Node Flowchart(string id, Node[] nodes, Connection[] connections, params (string Node, Gateway Kind)[] gateways)
    {
        var node = Wf.Node<Flowchart>(id).With(nodes);
        node.Connections.AddRange(connections);
        foreach (var (child, kind) in gateways) node.Gateways[child] = kind;
        return node;
    }

}
