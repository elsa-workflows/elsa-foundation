using System.Text.Json;
using System.Text.Json.Nodes;
using Kernel.Native;

namespace ElsaScript.Native;

/// <summary>Observational only. The Native frame owns scheduling and completion.</summary>
public sealed record CallMarker(string Frame, string? Name, Location At, int Sequence)
{
    public const string Prefix = "elsascript.call:";
}

internal sealed record Handler(int Target, string Name, int Depth);

internal sealed class Activation
{
    public int Position { get; set; }
    public int Executed { get; set; }
    public int Sequence { get; set; }
    public JsonObject Locals { get; set; } = [];
    public List<JsonNode?> Stack { get; set; } = [];
    public List<Handler> Handlers { get; set; } = [];

    public JsonNode? Pop()
    {
        var value = Stack[^1];
        Stack.RemoveAt(Stack.Count - 1);
        return value;
    }
    public JsonNode?[] Arguments(int n)
    {
        var result = new JsonNode?[n];
        for (var i = n - 1; i >= 0; i--)
            result[i] = Pop()?.DeepClone();
        return result;
    }
    public JsonObject Record(string[] names)
    {
        var values = Arguments(names.Length);
        var obj = new JsonObject();
        for (int i = 0; i < names.Length; i++)
            obj.Add(names[i], values[i]);
        return obj;
    }
    public void Next(string collection, string item)
    {
        var a = Locals[collection]!.AsArray();
        var i = Locals[collection + "i"]!.GetValue<int>();
        if (i < a.Count)
        {
            Locals[item] = a[i]?.DeepClone();
            Locals[collection + "i"] = i + 1;
        }
        Stack.Add(JsonValue.Create(i < a.Count));
    }
}

internal interface IFrameSink
{
    void Complete(JsonNode? result);
    void Fault(ActivityFault fault);
    void Schedule(Activation state, Instruction op, string tag, Dictionary<string, JsonNode?> scope);
}

// One Native composite per sequential scope. Only pure, bounded work is evaluated inline.
// Every activity, workflow call and fork yields to Elsa, with the continuation in the frame.
internal sealed class ScriptFrame : CompositeActivity
{
    [Input] public Instruction[] Instructions { get; set; } = [];
    [Input] public JsonObject Environment { get; set; } = [];

    protected override string? IterationOf(JsonNode? state, string? childTag,
        IReadOnlyDictionary<string, JsonNode?>? childScope, string? childLexicalScope) => childTag;
    protected override void Execute(CompositeContext context) => Run(new Sink(context), new() { Locals = Environment.DeepClone().AsObject() });
    protected override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        var state = context.GetState<Activation>();
        EndCall(context, state);
        state.Stack.Add(child.Result?.DeepClone());
        Run(new Sink(context), state);
    }
    protected override void OnChildFaulted(CompositeContext context, ChildFaulted child)
    {
        var state = context.GetState<Activation>();
        EndCall(context, state);
        if (Handle(new Sink(context), state, child.Fault))
            Run(new Sink(context), state);
    }

    private sealed class Sink(CompositeContext context) : IFrameSink
    {
        public void Complete(JsonNode? result) => context.Complete(result: result);
        public void Fault(ActivityFault fault) => context.Fault(fault);
        public void Schedule(Activation state, Instruction op, string tag, Dictionary<string, JsonNode?> scope)
        {
            context.SetState(state);
            if (op.Code == Op.Call)
                context.Record(CallMarker.Prefix + JsonSerializer.Serialize(new CallMarker(context.FrameId, op.Name, op.At, state.Sequence)));
            context.Schedule(context.Children[op.N], tag, scope);
        }
    }

    private void EndCall(CompositeContext context, Activation state)
    {
        if (Instructions[state.Position - 1].Code == Op.Call)
            context.Record(CallMarker.Prefix + JsonSerializer.Serialize(new CallMarker(context.FrameId, null, default, state.Sequence)));
    }

    internal static bool Handle(IFrameSink context, Activation state, ActivityFault fault)
    {
        if (state.Handlers.Count == 0)
        { context.Fault(fault); return false; }
        var h = state.Handlers[^1];
        state.Handlers.RemoveAt(state.Handlers.Count - 1);
        state.Stack.RemoveRange(h.Depth, state.Stack.Count - h.Depth);
        state.Locals[h.Name] = Faults.AsRecord(fault);
        state.Position = h.Target;
        return true;
    }

    internal void Run(IFrameSink context, Activation state)
    {
        var stack = state.Stack;
        var env = state.Locals;
        while (true)
        {
            var op = Instructions[state.Position++];
            if (++state.Executed > 100_000)
            {
                context.Fault(new("InstructionLimit", $"{op.At}: instruction budget exhausted."));
                return;
            }
            try
            {
                switch (op.Code)
                {
                    case Op.Push:
                        stack.Add(op.Data);
                        break;
                    case Op.Load:
                        stack.Add(env[op.Name]);
                        break;
                    case Op.Store:
                        env[op.Name] = state.Pop()?.DeepClone();
                        break;
                    case Op.Unpack:
                        var record = state.Pop()!.AsObject();
                        int n = op.Keys!.Length / 2;
                        for (int i = 0; i < n; i++)
                            env[op.Keys[n + i]] = record[op.Keys[i]]?.DeepClone();
                        break;
                    case Op.Pop:
                        state.Pop();
                        break;
                    case Op.Record:
                        stack.Add(state.Record(op.Keys!));
                        break;
                    case Op.Array:
                        stack.Add(new JsonArray(state.Arguments(op.N)));
                        break;
                    case Op.Values:
                        stack.Add(new JsonArray(state.Pop()!.AsObject().Select(pair => pair.Value?.DeepClone()).ToArray()));
                        break;
                    case Op.Field:
                        var parent = state.Pop()!;
                        stack.Add(parent is JsonArray a ? JsonValue.Create((long)a.Count) : parent[op.Name]);
                        break;
                    case Op.Item:
                        long index = Number(state.Pop());
                        var array = state.Pop()!.AsArray();
                        if (index < 0 || index >= array.Count)
                            throw new ArgumentOutOfRangeException(nameof(index));
                        stack.Add(array[(int)index]);
                        break;
                    case Op.Unary:
                        var value = state.Pop();
                        stack.Add(op.Name == "!" ? JsonValue.Create(!Bool(value)) : JsonValue.Create(checked(-Number(value))));
                        break;
                    case Op.Binary:
                        var b = state.Pop();
                        var left = state.Pop();
                        stack.Add(Binary(op, left, b));
                        break;
                    case Op.Jump:
                        state.Position = op.N;
                        break;
                    case Op.JumpFalse:
                        if (!Bool(state.Pop()))
                            state.Position = op.N;
                        break;
                    case Op.KeepWhen:
                        if (op.Name == "??" ? stack[^1] != null : Bool(stack[^1]) == (op.Name == "||"))
                            state.Position = op.N;
                        else
                            state.Pop();
                        break;
                    case Op.Try:
                        state.Handlers.Add(new(op.N, op.Name, stack.Count));
                        break;
                    case Op.Leave:
                        state.Handlers.RemoveAt(state.Handlers.Count - 1);
                        break;
                    case Op.Throw:
                        if (!Handle(context, state, Faults.FromRecord(state.Pop()!.AsObject())))
                            return;
                        break;
                    case Op.Call:
                    case Op.Fork:
                        var scope = new Dictionary<string, JsonNode?>
                        {
                            [Compiler.Local] = op.Code == Op.Call ? state.Record(op.Keys!) : env.DeepClone()
                        };
                        if (op.Code == Op.Fork && op.Name.Length > 0)
                            scope["__items"] = state.Pop()?.DeepClone();
                        var tag = (++state.Sequence).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        context.Schedule(state, op, tag, scope);
                        return;
                    case Op.Next:
                        state.Next(op.Name, op.Keys![0]);
                        break;
                    case Op.Return:
                        context.Complete(result: state.Pop()?.DeepClone());
                        return;
                    default:
                        throw new InvalidOperationException($"Unexpected instruction {op.Code}.");
                }
            }
            catch (Exception ex) when (ex is ArithmeticException or ArgumentOutOfRangeException)
            {
                if (!Handle(context, state, new(ex is ArithmeticException ? "Arithmetic" : "Index", $"{op.At}: {ex.Message}")))
                    return;
            }
        }
    }

    private static bool Bool(JsonNode? v) => v!.GetValue<bool>();
    private static long Number(JsonNode? v) => v!.Deserialize<long>();
    private static JsonNode Binary(Instruction op, JsonNode? left, JsonNode? right)
    {
        if (op.Name is "==" or "!=")
            return (op.Name == "==") == JsonNode.DeepEquals(left, right);
        if (op.Name == "+" && left?.GetValueKind() == JsonValueKind.String)
            return left.GetValue<string>() + right!.GetValue<string>();
        var a = Number(left);
        var b = Number(right);
        long number;
        checked
        {
            switch (op.Name)
            {
                case ">":
                    return a > b;
                case "<":
                    return a < b;
                case ">=":
                    return a >= b;
                case "<=":
                    return a <= b;
                case "+":
                    number = a + b;
                    break;
                case "-":
                    number = a - b;
                    break;
                case "*":
                    number = a * b;
                    break;
                case "/":
                    number = a / b;
                    break;
                case "%":
                    number = a % b;
                    break;
                default:
                    throw new InvalidOperationException(op.Name);
            }
        }
        if (op.N == 1 && number < 0)
            throw new ArithmeticException("Negative duration.");
        return number;
    }
}
