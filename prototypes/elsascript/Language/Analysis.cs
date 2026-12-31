using System.Text.Json;
using System.Text.Json.Nodes;

namespace ElsaScript;

public sealed record Shape(string Name, Shape? Element = null, Dictionary<string, Shape>? Fields = null,
    string[]? Choices = null, bool Optional = false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Omittable { get; init; }
    public static Shape Record(Dictionary<string, Shape> fields) => new("Record", Fields: fields);
    public Shape Array() => new("List", this);
    public static Shape Choice(params string[] labels) => new("String", Choices: labels);
    public override string ToString() =>
        (Element != null ? $"{Element}[]" : Choices != null ? string.Join("|", Choices) : Name) + (Optional ? "?" : "");

    public bool Accepts(Shape other)
    {
        if (other.Name == "null")
            return Optional;
        if (other.Optional && !Optional)
            return false;
        if (Fields != null && other.Fields != null)
            return other.Fields.Keys.All(Fields.ContainsKey) && Fields.All(kv =>
                other.Fields.TryGetValue(kv.Key, out var actual) ? kv.Value.Accepts(actual) : Omittable?.Contains(kv.Key) == true);
        if (Name != other.Name)
            return false;
        if (Element != null)
            return other.Element != null && Element.Accepts(other.Element);
        return Choices == null || other.Choices != null && other.Choices.All(Choices.Contains);
    }

    public bool Matches(JsonNode? value)
    {
        if (value == null)
            return Optional || Name == "Unit";
        if (Fields != null)
            return value is JsonObject obj && obj.All(kv => Fields.ContainsKey(kv.Key)) &&
                Fields.All(kv => obj.TryGetPropertyValue(kv.Key, out var v) ? kv.Value.Matches(v) : Omittable?.Contains(kv.Key) == true);
        if (Element != null)
            return value is JsonArray array && array.All(Element.Matches);
        if (value is not JsonValue v)
            return false;
        return Name switch
        {
            "Bool" => v.TryGetValue<bool>(out _),
            "Int" or "Duration" => long.TryParse(v.ToJsonString(), out var n) && (Name != "Duration" || n >= 0),
            "Unit" => false,
            "String" => v.TryGetValue<string>(out var text) && (Choices == null || Choices.Contains(text)),
            _ => v.TryGetValue<string>(out var id) && !string.IsNullOrWhiteSpace(id)
        };
    }
}

public sealed record Signature(Shape Result, params Shape[] Inputs);
public sealed record CallHelp(string[] Parameters, string Documentation, string Origin);
public sealed partial class Catalog
{
    public Dictionary<string, string> Unsupported { get; } = new();
    public Dictionary<string, CallHelp> Help { get; } = new();
    public Dictionary<string, Signature> Calls { get; } = new();
    public Dictionary<string, Shape> Types { get; } = new();
    public Catalog()
    {
        foreach (var n in new[] { "Int", "String", "Bool", "Duration", "Unit" })
            Types.Add(n, new(n));
        var s = Types["String"];
        var cause = Shape.Record(new() { ["path"] = s, ["code"] = s, ["message"] = s });
        Types.Add("FaultCause", cause);
        Types.Add("Fault", new("Fault", Fields: new() { ["code"] = s, ["message"] = s, ["causes"] = cause.Array() }));
    }
    public Shape Resolve(Shape type, Location at)
    {
        if (type.Element != null)
            return Resolve(type.Element, at).Array() with { Optional = type.Optional };
        if (type.Fields != null)
            return type with { Fields = type.Fields.ToDictionary(x => x.Key, x => Resolve(x.Value, at)) };
        if (!Types.TryGetValue(type.Name, out var known))
            throw new ScriptError(at, $"Unknown type '{type.Name}'.");
        return known with { Optional = type.Optional };
    }
}

public sealed record Script(Dictionary<string, Definition> Workflows, Dictionary<string, Signature> Signatures,
    Dictionary<Syntax, Shape> Expressions)
{
    // A caller can resolve all local bodies. Hosts can launch only workflows.
    public IReadOnlyDictionary<string, Definition> Definitions { get; init; } = Workflows;
    internal static Dictionary<string, Definition> Entries(Dictionary<string, Definition> definitions) =>
        definitions.Where(pair => !pair.Value.IsActivity).ToDictionary();

    public IReadOnlyDictionary<string, Export> Bindings { get; init; } = new Dictionary<string, Export>();
    public Dictionary<Syntax, Syntax> Expansions { get; init; } = new(ReferenceEqualityComparer.Instance);

    // Publication inspection still needs the declared identity when an import no longer binds.
    public static IReadOnlyDictionary<string, Definition> Declarations(string source) => Entries(new Parser(source).Parse());

    public static Script Compile(string source, Catalog catalog)
    {
        var parser = new Parser(source);
        var definitions = parser.Parse();
        return new Checker(definitions, catalog.Bind(parser.Imports)).Check();
    }
}

internal sealed class Checker(Dictionary<string, Definition> definitions, Catalog catalog, CursorProbe? probe = null)
{
    private sealed record Local(Shape Type, bool Mutable, Shape Declared, Location Declaration);
    private sealed class Scope : Dictionary<string, Local>
    {
        public Scope() { }
        public Scope(Scope parent, bool branch = false)
        {
            foreach (var (key, local) in parent)
                Add(key, branch ? local with { Mutable = false } : local);
        }
        public void Bind(string name, Shape type, Location at, bool mutable = false)
        {
            if (!TryAdd(name, new(type, mutable, type, at)))
                throw new ScriptError(at, $"Duplicate or shadowed binding '{name}'.");
        }
        public Local Find(string name, Location at) => TryGetValue(name, out var item) ? item
            : throw new ScriptError(at, $"Unknown binding '{name}'. Sibling results are visible only after a join.");
    }

    private readonly Dictionary<Syntax, Syntax> expansions = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Signature> signatures = new(catalog.Calls);
    private readonly HashSet<string> visiting = [];
    private readonly Dictionary<Syntax, Shape> expressions = new(ReferenceEqualityComparer.Instance);
    private static readonly Shape Bool = new("Bool"), Int = new("Int"), Unit = new("Unit");
    private sealed class Returns(Shape? expected)
    {
        public Shape? Expected { get; } = expected;
        public Shape? Type { get; private set; }
        public void Include(Shape type, Location at)
        {
            if (Expected == null && type.Choices != null)
                type = new("String");
            Type ??= Expected ?? type;
            Require(Type, type, at);
        }
    }

    internal Script Check()
    {
        foreach (var definition in definitions.Values)
            if (catalog.Calls.ContainsKey(definition.Name) || definition.Name == "values")
                throw new ScriptError(definition.At, $"'{definition.Name}' is already in the catalog.");
        foreach (var definition in definitions.Values)
            CheckWorkflow(definition);
        return new(Script.Entries(definitions), signatures, expressions)
        {
            Definitions = definitions, Bindings = catalog.Bound, Expansions = expansions
        };
    }

    private Signature CheckWorkflow(Definition d)
    {
        if (signatures.TryGetValue(d.Name, out var known))
            return known;
        if (visiting.Count >= 48 || !visiting.Add(d.Name))
            throw new ScriptError(d.At, "Recursive or excessively deep workflow call.");
        var env = new Scope();
        foreach (var (name, type) in d.Parameters)
            env.Bind(name, catalog.Resolve(type, d.At), d.At);
        var result = Result(d.Body, env, d.Result == null ? null : catalog.Resolve(d.Result, d.At));
        visiting.Remove(d.Name);
        return signatures[d.Name] = new(result, env.Values.Take(d.Parameters.Count).Select(l => l.Declared).ToArray());
    }

    private Shape Result(Syntax block, Scope env, Shape? expected)
    {
        if (block.Kind != Kind.Block)
            return Expression(block, env, expected);
        var returns = new Returns(expected);
        bool ends = Walk(block, env, returns, 0);
        if (!ends)
            returns.Include(Unit, block.At);
        return returns.Type ?? expected ?? Unit;
    }
    private static void Require(Shape expected, Shape actual, Location at)
    {
        if (!expected.Accepts(actual))
            throw new ScriptError(at, $"Expected {expected}, found {actual}.");
    }

    private static Shape Field(Shape source, string key, Location at)
    {
        if (source.Optional)
            throw new ScriptError(at, "Guard the nullable value before reading a field.");
        if (source.Element != null && key == "length")
            return Int;
        if (source.Fields?.TryGetValue(key, out var field) == true)
            return field;
        throw new ScriptError(at, $"Unknown field '{key}' on {source}.");
    }

    private static void Narrow(Syntax test, Scope env, bool positive)
    {
        if (test.Kind != Kind.Binary || test.Name is not ("==" or "!="))
            return;
        var left = test.Parts[0];
        var right = test.Parts[1];
        if (left.Kind != Kind.Read || right.Kind != Kind.Literal || !env.TryGetValue(left.Name, out var local))
            return;
        bool equal = positive == (test.Name == "==");
        if (right.Name == "null" && !equal)
            env[left.Name] = local with { Type = local.Type with { Optional = false } };
        if (right.Name == "String" && local.Type.Choices is { } choices)
            env[left.Name] = local with { Type = Shape.Choice(choices.Where(s => (s == right.Value!.GetValue<string>()) == equal).ToArray()) };
    }

    private static void Merge(Scope env, params Scope[] paths)
    {
        if (paths.Length == 0)
            return;
        foreach (var name in env.Keys.ToArray())
        {
            var a = paths[0][name];
            env[name] = paths.All(p => a.Type.Accepts(p[name].Type)) ? a : a with { Type = a.Declared };
        }
    }

    private bool Walk(Syntax node, Scope env, Returns returns, int loops)
    {
        var p = node.Parts;
        var at = node.At;
        switch (node.Kind)
        {
            case Kind.Construct:
                var block = catalog.Bound.GetValueOrDefault(node.Name)?.Block ??
                    throw new ScriptError(at, $"'{node.Name}' is not an imported block.");
                var call = p[0];
                var spec = signatures[call.Name];
                if (spec.Inputs.Length != call.Parts.Length)
                    throw new ScriptError(at, $"'{node.Name}' expects {spec.Inputs.Length} arguments.");
                for (int i = 0; i < call.Parts.Length; i++)
                    Require(spec.Inputs[i], Expression(call.Parts[i], env, spec.Inputs[i]), call.Parts[i].At);
                var children = node.Keys.Select((key,i) => (key, body:p[i+1])).ToDictionary(s => s.key, s => s.body);
                foreach (var key in node.Keys)
                    if (!block.Slots.Any(s => s.Name == key)) throw new ScriptError(children[key].At, $"Unknown slot '{key}' on '{node.Name}'.");
                foreach (var slot in block.Slots)
                    if (slot.Required && !children.ContainsKey(slot.Name)) throw new ScriptError(at, $"Missing slot '{slot.Name}'.");
                var expanded = block.Expand(new(at, call.Parts, children));
                expansions[node] = expanded;
                return Walk(expanded, new Scope(env), returns, loops);
            case Kind.Block:
                bool exits = false;
                foreach (var part in p)
                {
                    if (exits)
                        throw new ScriptError(part.At, "Unreachable statement.");
                    exits = Walk(part, env, returns, loops);
                }
                return exits;
            case Kind.Bind:
                var annotation = node.Annotation == null ? null : catalog.Resolve(node.Annotation, at);
                var value = Expression(p[0], env, annotation);
                if (annotation == null && value.Name == "null")
                    throw new ScriptError(at, "A null initializer needs a nullable type.");
                var assigned = annotation ?? (p[0].Kind == Kind.Literal && value.Choices != null ? new("String") : value);
                Require(assigned, value, at);
                env.Bind(node.Name, assigned, at, node.Keys[0] == "let");
                break;
            case Kind.Unpack:
                var record = Expression(p[0], env);
                int n = node.Keys.Length / 2;
                for (int i = 0; i < n; i++)
                    env.Bind(node.Keys[n + i], Field(record, node.Keys[i], at), at);
                break;
            case Kind.Assign:
                var target = env.Find(node.Name, at);
                if (!target.Mutable)
                    throw new ScriptError(at, $"Cannot assign '{node.Name}'. Only a local let is writable inside this branch.");
                Require(target.Declared, Expression(p[0], env, target.Declared), at);
                env[node.Name] = target with { Type = target.Declared };
                break;
            case Kind.Discard:
                Expression(p[0], env);
                break;
            case Kind.Throw:
                Require(catalog.Types["Fault"], Expression(p[0], env), at);
                return true;
            case Kind.Return:
                returns.Include(p.Length == 0 ? Unit : Expression(p[0], env, returns.Expected), at);
                return true;
            case Kind.If:
                Require(Bool, Expression(p[0], env), at);
                var yes = new Scope(env);
                var no = new Scope(env);
                Narrow(p[0], yes, true);
                Narrow(p[0], no, false);
                var y = Walk(p[1], yes, returns, loops);
                var z = Walk(p[2], no, returns, loops);
                if (!y || !z)
                    Merge(env, y ? no : yes, z ? yes : no);
                return y && z;
            case Kind.Try:
                var body = new Scope(env);
                var succeeded = Walk(p[0], body, returns, loops);
                var handler = new Scope(env);
                foreach (var (key, l) in env.Where(e => e.Value.Mutable))
                    handler[key] = l with { Type = l.Declared };
                handler.Bind(node.Name, catalog.Types["Fault"], at);
                var caught = Walk(p[1], handler, returns, loops);
                Merge(env, body, handler);
                return succeeded && caught;
            case Kind.While:
            case Kind.Do:
            case Kind.For:
                var inner = new Scope(env);
                foreach (var (key, l) in env.Where(e => e.Value.Mutable))
                    inner[key] = l with { Type = l.Declared };
                var source = Expression(p[0], node.Kind == Kind.For ? env : inner);
                if (node.Kind == Kind.For)
                    inner.Bind(node.Name, Item(source, at), at);
                else
                    Require(Bool, source, at);
                Walk(p[1], inner, returns, loops + 1);
                Merge(env, env, inner);
                return node.Kind != Kind.For && p[0] is { Kind: Kind.Literal, Name: "Bool" } &&
                       p[0].Value!.GetValue<bool>() && !HasBreak(p[1]);
            case Kind.Break:
            case Kind.Continue:
                if (loops == 0)
                    throw new ScriptError(at, "No enclosing sequential loop in this branch.");
                return true;
            default:
                throw new ScriptError(at, "Invalid statement.");
        }
        return false;
    }

    private static bool HasBreak(Syntax n) => n.Kind == Kind.Break ||
        (n.Kind is Kind.Block or Kind.Try or Kind.If && n.Parts.Any(HasBreak));
    private static Shape Item(Shape shape, Location at) => !shape.Optional && shape.Element != null
        ? shape.Element : throw new ScriptError(at, "Expected a list.");

    private Shape Expression(Syntax x, Scope env, Shape? expected = null)
    {
        var p = x.Parts;
        var at = x.At;
        if (probe != null && (probe.At == at || probe.EnclosingCall == at && probe.Bindings == null))
            probe.Bindings = env.ToDictionary(e => e.Key, e => (e.Value.Type, e.Value.Declaration));
        Shape E(int i) => Expression(p[i], env);
        Shape type;
        switch (x.Kind)
        {
            case Kind.Literal:
                type = x.Name == "String" ? Shape.Choice(x.Value!.GetValue<string>()) : new(x.Name);
                break;
            case Kind.Read:
                type = env.Find(x.Name, at).Type;
                break;
            case Kind.Field:
                var receiver = E(0);
                if (probe?.At == at) probe.Receiver = receiver;
                type = Field(receiver, x.Name, at);
                break;
            case Kind.Index:
                type = Item(E(0), at);
                Require(Int, E(1), at);
                break;
            case Kind.List:
                Shape? element = expected?.Element;
                foreach (var item in p)
                {
                    var current = Expression(item, env, element);
                    element ??= current.Choices != null ? new("String") : current;
                    Require(element, current, item.At);
                }
                if (element == null || element.Name == "null")
                    throw new ScriptError(at, "Specify the list element type.");
                type = element.Array();
                break;
            case Kind.Record:
            case Kind.Parallel:
                var fields = new Dictionary<string, Shape>();
                for (int i = 0; i < p.Length; i++)
                {
                    var hint = expected?.Fields?.GetValueOrDefault(x.Keys[i]);
                    if (expected?.Fields != null && hint == null)
                        throw new ScriptError(p[i].At, $"Unknown field '{x.Keys[i]}'. Expected {string.Join(", ", expected.Fields.Keys)}.");
                    fields[x.Keys[i]] = x.Kind == Kind.Parallel ? Result(p[i], new Scope(env, true), hint) : Expression(p[i], env, hint);
                    if (expected?.Name == "Record" && hint != null) Require(hint, fields[x.Keys[i]], p[i].At);
                }
                if (expected?.Fields != null)
                    foreach (var key in expected.Fields.Keys)
                        if (!fields.ContainsKey(key) && expected.Omittable?.Contains(key) != true)
                            throw new ScriptError(at, $"Missing required field '{key}'.");
                type = Shape.Record(fields);
                break;
            case Kind.Map:
                var scope = new Scope(env, true);
                scope.Bind(x.Name, Item(E(0), at), at);
                type = Result(p[1], scope, expected?.Element).Array();
                break;
            case Kind.Call when x.Name == "values":
                if (p.Length != 1 || E(0) is not { Optional: false, Fields.Count: > 0 } rec)
                    throw new ScriptError(at, "values expects one nonempty record.");
                var first = rec.Fields.Values.First();
                if (first.Choices != null)
                    first = new("String");
                foreach (var field in rec.Fields.Values)
                    Require(first, field, at);
                type = first.Array();
                break;
            case Kind.Call:
                if (catalog.Bound.GetValueOrDefault(x.Name)?.Block != null)
                    throw new ScriptError(at, $"'{x.Name}' requires a child block.");
                var sig = definitions.TryGetValue(x.Name, out var def) ? CheckWorkflow(def) :
                    signatures.GetValueOrDefault(x.Name) ?? throw new ScriptError(at, $"Unknown activity or workflow '{x.Name}'.");
                if (p.Length != sig.Inputs.Length)
                    throw new ScriptError(at, $"'{x.Name}' expects {sig.Inputs.Length} arguments.");
                var named = catalog.Bound.GetValueOrDefault(x.Name)?.NamedInputs;
                for (int i = 0; i < p.Length; i++)
                {
                    var hint = p[i].Kind == Kind.Record && named != null ? named : sig.Inputs[i];
                    var actual = Expression(p[i], env, hint);
                    Require(actual.Fields != null && named != null ? named : hint, actual, p[i].At);
                }
                type = sig.Result;
                break;
            case Kind.Unary:
                type = x.Name == "!" ? Bool : Int;
                Require(type, E(0), at);
                break;
            case Kind.Binary:
                type = Binary(x, E(0), E(1));
                break;
            default:
                throw new ScriptError(at, "Invalid expression.");
        }
        if (probe?.At == at) probe.Type = type;
        return expressions[x] = type;
    }

    private static Shape Binary(Syntax x, Shape a, Shape b)
    {
        if (x.Name == "??" && a.Optional)
        {
            var plain = a with { Optional = false };
            Require(plain, b, x.At);
            return plain;
        }
        if (x.Name is "==" or "!=")
        {
            if (a.Name == "null" && b.Optional || b.Name == "null" && a.Optional)
                return Bool;
            if (a.Name == b.Name && a.Name is "Int" or "Bool" or "String" or "Duration")
            {
                if (a.Choices != null && b.Choices != null && !a.Choices.Intersect(b.Choices).Any() &&
                    (x.Parts[0].Kind != Kind.Literal || x.Parts[1].Kind != Kind.Literal))
                    throw new ScriptError(x.At, "String choices cannot match.");
                return Bool;
            }
        }
        if (!a.Optional && !b.Optional && a.Name == b.Name)
        {
            if (a.Name is "Int" or "Duration" && x.Name is ">" or ">=" or "<" or "<=")
                return Bool;
            if (a.Name is "Int" or "Duration" && x.Name is "+" or "-")
                return a;
            if (a.Name == "Int" && x.Name is "*" or "/" or "%")
                return Int;
            if (a.Name == "String" && x.Name == "+")
                return new("String");
            if (a.Name == "Bool" && x.Name is "&&" or "||")
                return Bool;
        }
        throw new ScriptError(x.At, $"Cannot apply '{x.Name}' to {a} and {b}.");
    }
}
