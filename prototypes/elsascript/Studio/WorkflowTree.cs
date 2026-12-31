using ElsaScript;

namespace Innovation.Studio;

internal sealed record TimeoutEdit(int Start, string Literal);
internal sealed record Step(string Label, string Kind, Step[] Children, int? Line = null, TimeoutEdit? Timeout = null, int? From = null, int? To = null, int Column = 1);

internal static class WorkflowTree
{
    // Send one body per declaration. Repeated calls expand independently in the client.
    internal static Dictionary<string, Step> Activities(Script script, string source) =>
        script.Definitions.Values.Where(d => d.IsActivity).ToDictionary(d => d.Name,
            d => Visit(d.Body, source, script) with { Label = d.Name, Line = d.At.Line, Column = d.At.Column });

    internal static Step Visit(Syntax node, string source, Script script)
    {
        Step Child(Syntax x) => Visit(x, source, script);
        Step Branch(Syntax part, int i) => new(node.Keys[i], "branch", [Child(part)]);
        if (node.Kind is Kind.Bind or Kind.Unpack or Kind.Discard or Kind.Assign &&
            node.Parts[0].Kind is Kind.Call or Kind.Parallel or Kind.Map) return Child(node.Parts[0]);
        if (node.Kind == Kind.Construct)
        {
            var block = script.Bindings[node.Name].Block!;
            var children = node.Keys.Select((key, index) =>
            {
                var slot = block.Slots.Single(s => s.Name == key);
                var child = node.Parts[index + 1];
                return new Step(slot.Label, "branch", [Child(child)], child.At.Line, Column: child.At.Column);
            });
            return new(block.Label, "group", [.. node.Parts[0].Parts.SelectMany(Calls).Select(Child), .. children],
                node.At.Line, From: node.CallRange?.Start, To: node.CallRange?.End, Column: node.At.Column);
        }
        if (node.Kind == Kind.Parallel)
            return new("Parallel", "parallel", node.Parts.Select(Branch).ToArray(), node.At.Line, Column: node.At.Column);
        if (node.Kind == Kind.If)
        {
            var branches = new[] { new Step("Then", "branch", [Child(node.Parts[1])]),
                new Step("Else", "branch", node.Parts[2].Parts.Length == 0 ? [] : [Child(node.Parts[2])]) };
            return new("If " + Expression(node.Parts[0]), "decision", [.. Calls(node.Parts[0]).Select(Child), .. branches], node.At.Line, Column: node.At.Column);
        }
        if (node.Kind == Kind.Try)
            return new("Try", "group", [Child(node.Parts[0]), new("Catch", "branch", [Child(node.Parts[1])])], node.At.Line, Column: node.At.Column);
        if (node.Kind is Kind.For or Kind.Map or Kind.While or Kind.Do)
        {
            var limit = node.Limit == int.MaxValue ? "" : $" · limit {node.Limit}";
            var loop = node.Kind switch
            {
                Kind.Map => $"Parallel for {node.Name}{limit}", Kind.For => $"For {node.Name}",
                Kind.Do => "Do while " + Expression(node.Parts[0]), _ => "While " + Expression(node.Parts[0])
            };
            return new(loop, "loop", [Child(node.Parts[1])], node.At.Line, Column: node.At.Column);
        }
        if (node.Kind == Kind.Block)
            return new(node.Name, node.Name.Length == 0 ? "block" : "sequence", node.Parts.Select(Child).ToArray(), node.At.Line, Column: node.At.Column);
        if (node.Kind == Kind.Call)
        {
            TimeoutEdit? edit = null;
            if (node.Name == "independentReview" && node.Parts is [_, { Kind: Kind.Record } options] &&
                Array.IndexOf(options.Keys, "reassignAfter") is int index && index >= 0 &&
                options.Parts[index] is { Kind: Kind.Literal, Name: "Duration", LiteralRange: { } range })
                edit = new(range.Start, source.Substring(range.Start, range.Length));
            var kind = script.Definitions.GetValueOrDefault(node.Name)?.IsActivity == true ? "localActivity" : "call";
            return new(node.Name, kind, node.Parts.SelectMany(Calls).Select(Child).ToArray(), node.At.Line, edit,
                node.CallRange?.Start, node.CallRange?.End, node.At.Column);
        }
        var label = node.Kind switch
        {
            Kind.Bind => "Set " + node.Name, Kind.Assign => "Update " + node.Name,
            Kind.Return when node.Parts.Length > 0 => "Return " + Expression(node.Parts[0]),
            _ => node.Kind.ToString()
        };
        return new(label, "step", node.Parts.SelectMany(Calls).Select(Child).ToArray(), node.At.Line, Column: node.At.Column);
    }

    private static IEnumerable<Syntax> Calls(Syntax node) => node.Kind is Kind.Call or Kind.Parallel or Kind.Map
        ? [node] : node.Parts.SelectMany(Calls);

    private static string Expression(Syntax x) => x.Kind switch
    {
        Kind.Read => x.Name, Kind.Field => Expression(x.Parts[0]) + "." + x.Name,
        Kind.Unary => x.Name + Expression(x.Parts[0]),
        Kind.Binary => $"{Expression(x.Parts[0])} {x.Name} {Expression(x.Parts[1])}",
        Kind.Call => x.Name + "(…)", Kind.Literal => x.Value?.ToJsonString() ?? "null",
        Kind.Record => "{ " + string.Join(", ", x.Keys) + " }", _ => "…"
    };
}
