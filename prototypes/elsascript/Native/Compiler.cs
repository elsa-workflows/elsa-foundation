using System.Text.Json.Nodes;
using Kernel.Native;

namespace ElsaScript.Native;

/// <summary>Bind only operations explicitly installed by the compiling host.</summary>
public delegate Node ActivityFactory(string id, string name, IReadOnlyList<Binding> arguments);

internal enum Op
{
    Push, Load, Store, Unpack, Pop, Record, Array, Field, Item, Values, Unary, Binary,
    Jump, JumpFalse, KeepWhen, Try, Leave, Throw, Call, Fork, Next, Return
}
internal sealed record Instruction(Op Code, Location At, string Name = "", int N = 0, string[]? Keys = null, JsonNode? Data = null);
internal sealed record JoinSpec(string[] Keys, string? Item, int Limit);

/// <summary>Lower scopes into Native composites. Each effect is a distinct, inspectable Native node.</summary>
public sealed class Compiler(Script program, ActivityFactory factory)
{
    internal const string Local = "__elsaScriptFrame";

    public Workflow Build(string entry, string version) => new Lowering(program, factory).Build(entry, version);
}

// Node ordinals belong to one compilation, even if a host shares a Compiler across callers.
internal sealed class Lowering(Script program, ActivityFactory factory)
{
    private readonly Script script = program;
    private readonly ActivityFactory bind = factory;
    private const string Local = Compiler.Local;
    private int serial;
    private string Id(Location at, string label)
    {
        if (++serial > 10_000)
            throw new ScriptError(at, "Expanded workflow exceeds 10,000 nodes.");
        return $"L{at.Line}_{at.Column}_{label}_{serial}";
    }

    public Workflow Build(string entry, string version)
    {
        if (!script.Workflows.TryGetValue(entry, out var d))
            throw new ScriptError(new(1, 1), $"Missing entry '{entry}'.");
        var root = Frame(d.Body, entry, "input");
        root.Capture("output");
        return Wf.Workflow(version, root, ("output", null));
    }

    internal Instruction[] Sequential(string entry)
    {
        var builder = new Code(this, Wf.Node<ScriptFrame>("root"));
        builder.Body(script.Workflows[entry].Body);
        return builder.Tape.ToArray();
    }

    private Node Frame(Syntax body, string label, string scope = Local)
    {
        var node = Wf.Node<ScriptFrame>(Id(body.At, label), (nameof(ScriptFrame.Environment), Binding.Var(scope)));
        var builder = new Code(this, node);
        builder.Body(body);
        node.Inputs[nameof(ScriptFrame.Instructions)] = Binding.Literal(builder.Tape.ToArray());
        return node;
    }

    private Node Join(Syntax x)
    {
        var list = x.Kind == Kind.Map;
        var spec = new JoinSpec(x.Keys, list ? x.Name : null, x.Limit);
        var fork = Wf.Node<JoinFrame>(Id(x.At, "join"),
            (nameof(JoinFrame.Spec), Binding.Literal(spec)),
            (nameof(JoinFrame.Environment), Binding.Var(Local)),
            (nameof(JoinFrame.Items), list ? Binding.Var("__items") : Binding.Literal(null)));
        if (list)
            fork.With(Frame(x.Parts[1], "item"));
        else
            for (int i = 0; i < x.Parts.Length; i++)
                fork.With(Frame(x.Parts[i], x.Keys[i]));
        return fork;
    }
    private sealed class Loop(int handlerDepth)
    {
        public readonly int HandlerDepth = handlerDepth;
        public List<int> Breaks { get; } = [];
        public List<int> Continues { get; } = [];
    }
    private sealed class Code(Lowering owner, Node node)
    {
        internal readonly List<Instruction> Tape = [];
        private int handlers;
        private readonly Stack<Loop> loops = new();
        private int Emit(Op op, Syntax x, string name = "", int n = 0, string[]? keys = null, JsonNode? data = null)
        {
            Tape.Add(new(op, x.At, name, n, keys, data));
            return Tape.Count - 1;
        }
        private void Patch(int address) => Tape[address] = Tape[address] with { N = Tape.Count };
        private void PatchAll(List<int> addresses) { foreach (var a in addresses) Patch(a); }
        private void AddChild(Op op, Syntax x, Node child, string[] keys)
        {
            Emit(op, x, x.Name, node.Children.Count, keys);
            node.Children.Add(child);
        }
        public void Body(Syntax body)
        {
            if (body.Kind == Kind.Block)
            { Statement(body); Emit(Op.Push, body); }
            else
                Expression(body);
            Emit(Op.Return, body);
        }
        private void Statement(Syntax x)
        {
            var p = x.Parts;
            switch (x.Kind)
            {
                case Kind.Construct:
                    Statement(owner.script.Expansions[x]);
                    break;
                case Kind.Block:
                    foreach (var child in p)
                        Statement(child);
                    break;
                case Kind.Discard:
                    Expression(p[0]);
                    Emit(Op.Pop, x);
                    break;
                case Kind.Bind:
                case Kind.Assign:
                    Expression(p[0]);
                    Emit(Op.Store, x, x.Name);
                    break;
                case Kind.Unpack:
                    Expression(p[0]);
                    Emit(Op.Unpack, x, keys: x.Keys);
                    break;
                case Kind.Return:
                    if (p.Length == 0)
                        Emit(Op.Push, x);
                    else
                        Expression(p[0]);
                    Emit(Op.Return, x);
                    break;
                case Kind.Throw:
                    Expression(p[0]);
                    Emit(Op.Throw, x);
                    break;
                case Kind.If:
                    Expression(p[0]);
                    var skip = Emit(Op.JumpFalse, x);
                    Statement(p[1]);
                    var end = Emit(Op.Jump, x);
                    Patch(skip);
                    Statement(p[2]);
                    Patch(end);
                    break;
                case Kind.Try:
                    var trap = Emit(Op.Try, x, x.Name);
                    handlers++;
                    Statement(p[0]);
                    handlers--;
                    Emit(Op.Leave, x);
                    var after = Emit(Op.Jump, x);
                    Patch(trap);
                    Statement(p[1]);
                    Patch(after);
                    break;
                case Kind.Break:
                case Kind.Continue:
                    var loop = loops.Peek();
                    for (int i = loop.HandlerDepth; i < handlers; i++)
                        Emit(Op.Leave, x);
                    (x.Kind == Kind.Break ? loop.Breaks : loop.Continues).Add(Emit(Op.Jump, x));
                    break;
                case Kind.Do:
                case Kind.While:
                case Kind.For:
                    Iterate(x);
                    break;
                default:
                    throw new ScriptError(x.At, "Unexpected statement.");
            }
        }

        private void Iterate(Syntax x)
        {
            var loop = new Loop(handlers);
            loops.Push(loop);
            string key = "$" + Tape.Count;
            if (x.Kind == Kind.For)
            {
                Expression(x.Parts[0]);
                Emit(Op.Store, x, key);
                Emit(Op.Push, x, data: JsonValue.Create(0));
                Emit(Op.Store, x, key + "i");
            }
            int start = Tape.Count;
            if (x.Kind == Kind.Do)
                Statement(x.Parts[1]);
            PatchAll(loop.Continues);
            if (x.Kind == Kind.For)
                Emit(Op.Next, x, key, keys: [x.Name]);
            else
                Expression(x.Parts[0]);
            var done = Emit(Op.JumpFalse, x);
            if (x.Kind != Kind.Do)
            {
                Statement(x.Parts[1]);
                foreach (var i in loop.Continues)
                    Tape[i] = Tape[i] with { N = start };
            }
            Emit(Op.Jump, x, n: start);
            Patch(done);
            PatchAll(loop.Breaks);
            loops.Pop();
        }

        private void Expression(Syntax x)
        {
            var p = x.Parts;
            switch (x.Kind)
            {
                case Kind.Literal:
                    Emit(Op.Push, x, data: x.Value);
                    break;
                case Kind.Read:
                    Emit(Op.Load, x, x.Name);
                    break;
                case Kind.Field:
                    Expression(p[0]);
                    Emit(Op.Field, x, x.Name);
                    break;
                case Kind.Index:
                    Expression(p[0]);
                    Expression(p[1]);
                    Emit(Op.Item, x);
                    break;
                case Kind.Unary:
                    Expression(p[0]);
                    Emit(Op.Unary, x, x.Name);
                    break;
                case Kind.Binary when x.Name is "&&" or "||" or "??":
                    Expression(p[0]);
                    var next = Emit(Op.KeepWhen, x, x.Name);
                    Expression(p[1]);
                    Patch(next);
                    break;
                case Kind.Binary:
                    Expression(p[0]);
                    Expression(p[1]);
                    Emit(Op.Binary, x, x.Name, owner.script.Expressions[x].Name == "Duration" ? 1 : 0);
                    break;
                case Kind.List:
                case Kind.Record:
                    foreach (var v in p)
                        Expression(v);
                    Emit(x.Kind == Kind.List ? Op.Array : Op.Record, x, n: p.Length, keys: x.Keys);
                    break;
                case Kind.Call when x.Name == "values":
                    Expression(p[0]);
                    Emit(Op.Values, x);
                    break;
                case Kind.Call:
                    foreach (var arg in p)
                        Expression(arg);
                    if (owner.script.Workflows.TryGetValue(x.Name, out var d))
                        AddChild(Op.Call, x, owner.Frame(d.Body, x.Name), [.. d.Parameters.Keys]);
                    else
                    {
                        var keys = Enumerable.Range(0, p.Length).Select(i => "arg" + i).ToArray();
                        var inputs = keys.Select(k => Binding.Var(Local, k)).ToArray();
                        AddChild(Op.Call, x, owner.bind(owner.Id(x.At, x.Name), x.Name, inputs), keys);
                    }
                    break;
                case Kind.Map:
                case Kind.Parallel:
                    if (x.Kind == Kind.Map)
                        Expression(p[0]);
                    AddChild(Op.Fork, x, owner.Join(x), []);
                    break;
                default:
                    throw new ScriptError(x.At, "Unexpected expression.");
            }
        }
    }
}
