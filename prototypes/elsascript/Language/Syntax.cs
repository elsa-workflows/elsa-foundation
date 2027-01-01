using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Primitives.Versioning;

namespace ElsaScript;

public readonly record struct Location(int Line, int Column)
{
    public override string ToString() => $"{Line}:{Column}";
}

public sealed class ScriptError(Location at, string message) : Exception($"{at}: {message}")
{
    public Location At { get; } = at;
}

internal readonly record struct Token(string Text, Location At, int Offset);

internal static class Lexer
{
    internal static List<Token> Scan(string source, bool editing = false)
    {
        if (source.Length > 256_000)
            throw new ScriptError(new(1, 1), "Source exceeds 256,000 characters.");
        var tokens = new List<Token>();
        int i = 0, line = 1, column = 1;
        char Peek(int n = 0) => i + n < source.Length ? source[i + n] : '\0';
        void Take()
        {
            if (source[i++] == '\n')
            { line++; column = 1; }
            else
                column++;
        }
        while (i < source.Length)
        {
            var start = i;
            var at = new Location(line, column);
            char c = Peek();
            if (char.IsWhiteSpace(c))
            { Take(); continue; }
            if (c == '/' && Peek(1) == '/')
            {
                while (i < source.Length && Peek() != '\n')
                    Take();
                if (editing) tokens.Add(new(source[start..i], at, start));
                continue;
            }
            if (c == '/' && Peek(1) == '*')
            {
                Take();
                Take();
                while (i < source.Length && !(Peek() == '*' && Peek(1) == '/'))
                    Take();
                if (i < source.Length) { Take(); Take(); }
                else if (!editing) throw new ScriptError(at, "Unterminated comment.");
                if (editing) tokens.Add(new(source[start..i], at, start));
                continue;
            }
            if (c == '"')
            {
                Take();
                while (i < source.Length && Peek() != '"')
                {
                    if (Peek() == '\\')
                        Take();
                    if (i < source.Length)
                        Take();
                }
                if (i < source.Length) Take();
                else if (!editing) throw new ScriptError(at, "Unterminated string.");
            }
            else if (char.IsAsciiLetterOrDigit(c) || c == '_')
                while (char.IsAsciiLetterOrDigit(Peek()) || Peek() == '_')
                    Take();
            else if (i + 1 < source.Length && source.Substring(i, 2) is "==" or "!=" or ">=" or "<=" or "&&" or "||" or "??")
            {
                Take();
                Take();
            }
            else if (editing || "@{}()[]=!,;:.?+-*/%<>".Contains(c))
                Take();
            else
                throw new ScriptError(at, $"Unexpected character '{c}'.");
            tokens.Add(new(source[start..i], at, start));
        }
        tokens.Add(new("<end>", new(line, column), source.Length));
        return tokens;
    }

    internal static (long Value, bool IsDuration) Number(Token t)
    {
        var n = t.Text.TakeWhile(char.IsAsciiDigit).Count();
        if (n == 0 || (n > 1 && t.Text[0] == '0') ||
            !long.TryParse(t.Text.AsSpan(0, n), NumberStyles.None, CultureInfo.InvariantCulture, out long value))
            throw new ScriptError(t.At, "Invalid integer.");
        var factor = t.Text[n..] switch
        {
            "" or "ms" => 1,
            "s" => 1000,
            "m" => 60000,
            "h" => 3600000,
            "d" => 86400000,
            _ => throw new ScriptError(t.At, "Expected an integer or duration (ms, s, m, h, d).")
        };
        if (value > long.MaxValue / factor)
            throw new ScriptError(t.At, "Duration out of range.");
        return (value * factor, n < t.Text.Length);
    }
}

public enum Kind
{
    Block, Bind, Unpack, Assign, Discard, If, While, Do, For, Break, Continue, Return, Try, Throw,
    Literal, Read, Field, Index, Unary, Binary, Call, Record, List, Parallel, Map, Construct
}

public sealed record Syntax(Kind Kind, Location At, string Name = "", params Syntax[] Parts)
{
    public string[] Keys { get; init; } = [];
    public JsonNode? Value { get; init; }
    public Shape? Annotation { get; init; }
    public int Limit { get; init; } = int.MaxValue;
    public (int Start, int End)? CallRange { get; init; }
    public (int Start, int Length)? LiteralRange { get; init; }
}

public sealed record Definition(string Name, Location At, Dictionary<string, Shape> Parameters, Shape? Result, Syntax Body,
    string? Id = null, string? Version = null)
{
    public bool IsActivity { get; init; }
    public bool IsExported { get; init; }
}

internal sealed partial class Parser(string source)
{
    private readonly List<Token> tokens = Lexer.Scan(source);
    private int index, depth;
    private Token Here => tokens[index];
    private Token Take() => Here.Text == "<end>" ? throw Error("Unexpected end of source.") : tokens[index++];
    private ScriptError Error(string message) => new(Here.At, message);
    private bool Eat(string value)
    {
        if (Here.Text != value)
            return false;
        Take();
        return true;
    }
    private void Need(string value)
    {
        if (!Eat(value))
            throw Error($"Expected '{value}', found '{Here.Text}'.");
    }
    private string Name()
    {
        if (!(char.IsAsciiLetter(Here.Text[0]) || Here.Text[0] == '_') ||
            Here.Text is "workflow" or "const" or "let" or "if" or "else" or "for" or "of" or "while" or "do"
            or "return" or "break" or "continue" or "parallel" or "limit" or "try" or "catch" or "throw" or "true" or "false" or "null")
            throw Error("Expected an identifier.");
        return Take().Text;
    }
    private T Guard<T>(Func<T> parse)
    {
        if (++depth > 160)
            throw Error("Nesting limit exceeded.");
        var node = parse();
        depth--;
        return node;
    }
    private T[] Items<T>(string close, Func<T> read)
    {
        var result = new List<T>();
        while (!Eat(close))
        {
            result.Add(read());
            if (!Eat(","))
            { Need(close); break; }
        }
        return result.ToArray();
    }
    private string Unique(ICollection<string> names)
    {
        var at = Here.At;
        var name = Name();
        if (names.Contains(name))
            throw new ScriptError(at, $"Duplicate name '{name}'.");
        return name;
    }
    private Dictionary<string, Shape> Fields(string close)
    {
        var fields = new Dictionary<string, Shape>();
        Items(close, () =>
        {
            var name = Unique(fields.Keys);
            Need(":");
            return fields[name] = Type();
        });
        return fields;
    }
    private Shape Type() => Guard(() =>
    {
        Shape shape = Eat("{") ? Shape.Record(Fields("}")) : new Shape(Name());
        int count = 0;
        while (Here.Text is "[" or "?")
        {
            if (++count > 30)
                throw Error("Too many type suffixes.");
            if (Eat("["))
            { Need("]"); shape = shape.Array(); }
            else
            { Need("?"); if (shape.Optional) throw Error("Repeated nullable marker."); shape = shape with { Optional = true }; }
        }
        return shape;
    });
    public List<Import> Imports { get; } = [];
    public int ReadImports()
    {
        var offset = ReadHeader().BodyOffset;
        while (Eat("import"))
        {
            Need("{");
            var names = Items("}", () =>
            {
                var at = Here.At;
                var name = Name();
                return (name, alias: Eat("as") ? Name() : name, at);
            });
            if (names.Length == 0) throw Error("Choose a symbol to import.");
            Need("from");
            var token = Take();
            if (!token.Text.StartsWith('"')) throw new ScriptError(token.At, "Expected a quoted package name.");
            string module;
            try { module = JsonSerializer.Deserialize<string>(token.Text)!; }
            catch (JsonException) { throw new ScriptError(token.At, "Invalid package name."); }
            var parts = module.Split('@', 2);
            foreach (var item in names)
                Imports.Add(new(parts[0], item.name, item.alias, parts.ElementAtOrDefault(1), item.at));
            Eat(";");
        }
        return offset;
    }

    public Dictionary<string, Definition> Parse()
    {
        ReadImports();
        var defs = new Dictionary<string, Definition>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        do
        {
            string? id = null, version = null;
            while (Eat("@"))
            {
                var key = Take();
                Need("(");
                var literal = Take();
                if (!literal.Text.StartsWith('"'))
                    throw new ScriptError(literal.At, "Expected a quoted annotation value.");
                string value;
                try { value = JsonSerializer.Deserialize<string>(literal.Text)!; }
                catch (JsonException) { throw new ScriptError(literal.At, "Invalid annotation string."); }
                Need(")");
                switch (key.Text)
                {
                    case "id" when id is null:
                        if (string.IsNullOrWhiteSpace(value) || value != value.Trim() || value.Any(char.IsControl))
                            throw new ScriptError(literal.At, "Expected a non-empty @id without surrounding spaces or control characters.");
                        if (!ids.Add(value))
                            throw new ScriptError(literal.At, $"Duplicate workflow @id '{value}'.");
                        id = value;
                        break;
                    case "version" when version is null:
                        if (!SemVer.TryParse(value, out _))
                            throw new ScriptError(literal.At, "Expected a semantic version such as 1.0.0.");
                        version = value;
                        break;
                    case "id" or "version": throw new ScriptError(key.At, $"Duplicate @{key.Text}.");
                    default: throw new ScriptError(key.At, $"Unknown annotation @{key.Text}.");
                }
            }
            if (version != null && id == null)
                throw Error("@version requires @id.");
            var at = Here.At;
            var exported = Eat("export");
            var activity = Eat("activity");
            if (exported && !activity) throw Error("Only an activity can be exported.");
            if (!activity) Need("workflow");
            if (activity && id != null)
                throw Error("A local activity cannot have @id or @version.");
            var name = Unique(defs.Keys);
            Need("(");
            var parameters = Fields(")");
            var result = Eat(":") ? Type() : null;
            defs[name] = new(name, at, parameters, result, Block(), id, version) { IsActivity = activity, IsExported = exported };
        } while (Here.Text != "<end>");
        if (defs.Values.All(d => d.IsActivity))
            throw new ScriptError(new(1, 1), "Declare a workflow to run these local activities.");
        return defs;
    }

    private Syntax Block() => Guard(() =>
    {
        var at = Here.At;
        Need("{");
        var list = new List<Syntax>();
        while (!Eat("}"))
            list.Add(Statement());
        return new Syntax(Kind.Block, at, "", [.. list]);
    });
    private Syntax Body() => Here.Text == "{" ? Block() : new(Kind.Block, Here.At, "", Statement());
    private Syntax Condition() { Need("("); var value = Expr(); Need(")"); return value; }

    private Syntax Statement() => Guard(() =>
    {
        var t = Here;
        Syntax result;
        // Keep sequence(...) available as a normal imported or local call.
        if (t.Text == "sequence" && tokens[index + 1].Text.StartsWith('"'))
        {
            Take();
            var label = Take();
            string? name;
            try { name = JsonSerializer.Deserialize<string>(label.Text); }
            catch (JsonException) { throw new ScriptError(label.At, "Invalid sequence name."); }
            if (string.IsNullOrWhiteSpace(name))
                throw new ScriptError(label.At, "Give the sequence a name.");
            return Block() with { At = t.At, Name = name };
        }
        if (Eat("if"))
        {
            var test = Condition();
            var yes = Body();
            return new Syntax(Kind.If, t.At, "", test, yes, Eat("else") ? Body() : new(Kind.Block, t.At));
        }
        if (Eat("while"))
            return new Syntax(Kind.While, t.At, "", Condition(), Body());
        if (Eat("for"))
            return Iteration(t, false);
        if (Eat("try"))
        {
            var body = Block();
            Need("catch");
            Need("(");
            var name = Name();
            Need(")");
            return new Syntax(Kind.Try, t.At, name, body, Block());
        }
        if (Eat("do"))
        {
            var body = Block();
            Need("while");
            result = new(Kind.Do, t.At, "", Condition(), body);
        }
        else if (Eat("const") || Eat("let"))
        {
            if (t.Text == "const" && Eat("{"))
            {
                var fields = new List<string>();
                var names = Items("}", () =>
                {
                    var key = Unique(fields);
                    fields.Add(key);
                    return Eat(":") ? Name() : key;
                });
                if (names.Length == 0)
                    throw Error("Choose at least one field.");
                Need("=");
                result = new(Kind.Unpack, t.At, "", Expr()) { Keys = [.. fields, .. names] };
            }
            else
            {
                var name = Name();
                var type = Eat(":") ? Type() : null;
                Need("=");
                result = new(Kind.Bind, t.At, name, Expr()) { Keys = [t.Text], Annotation = type };
            }
        }
        else if (Eat("return"))
        {
            bool bare = Here.At.Line != t.At.Line || Here.Text is ";" or "}";
            result = bare ? new(Kind.Return, t.At) : new(Kind.Return, t.At, "", Expr());
        }
        else if (Eat("throw"))
        {
            if (Here.At.Line != t.At.Line)
                throw Error("Put the thrown fault on the same line.");
            result = new(Kind.Throw, t.At, "", Expr());
        }
        else if (Eat("break") || Eat("continue"))
            result = new(t.Text == "break" ? Kind.Break : Kind.Continue, t.At);
        else if (t.Text != "<end>" && tokens[index + 1].Text == "=")
        {
            var name = Name();
            Need("=");
            result = new(Kind.Assign, t.At, name, Expr());
        }
        else
        {
            var call = Expr();
            if (call.Kind != Kind.Call)
                throw new ScriptError(t.At, "Only a call may be discarded.");
            if (Here.Text == "{")
            {
                var slots = new List<string> { "body" };
                var parts = new List<Syntax> { call, Block() };
                while (Here.Text != "<end>" && tokens[index + 1].Text == "{" && Here.Text is not ("try" or "do" or "else"))
                {
                    slots.Add(Unique(slots));
                    parts.Add(Block());
                }
                Eat(";");
                return new Syntax(Kind.Construct, t.At, call.Name, [.. parts]) { Keys = [.. slots], CallRange = call.CallRange };
            }
            result = new(Kind.Discard, t.At, "", call);
        }
        if (!Eat(";") && Here.Text != "}" && tokens[index - 1].At.Line == Here.At.Line)
            throw Error("Expected a newline or ';'.");
        return result;
    });

    private Syntax Iteration(Token t, bool parallel)
    {
        Need("(");
        var name = Name();
        Need("of");
        var list = Expr();
        Need(")");
        var limit = int.MaxValue;
        if (parallel && Eat("limit"))
        {
            var n = Lexer.Number(Take());
            if (n.IsDuration || n.Value is < 1 or > int.MaxValue)
                throw new ScriptError(t.At, "Limit must be a positive integer.");
            limit = (int)n.Value;
        }
        return new(parallel ? Kind.Map : Kind.For, t.At, name, list, Block()) { Limit = limit };
    }

    private static int Power(string op) => op switch
    {
        "??" => 1,
        "||" => 2,
        "&&" => 3,
        "==" or "!=" => 4,
        "<" or "<=" or ">" or ">=" => 5,
        "+" or "-" => 6,
        "*" or "/" or "%" => 7,
        _ => 0
    };

    private Syntax Expr(int min = 1) => Guard(() =>
    {
        var node = Atom();
        var last = 0;
        for (int links = 0; ; links++)
        {
            var t = Here;
            if (links > 128)
                throw Error("Expression too complex.");
            if (Eat("."))
                node = new(Kind.Field, t.At, Name(), node);
            else if (Eat("["))
            { node = new(Kind.Index, t.At, "", node, Expr()); Need("]"); }
            else
            {
                var power = Power(t.Text);
                if (power < min)
                    break;
                if (power == last && power is 4 or 5)
                    throw Error("Comparisons cannot be chained.");
                Take();
                last = power;
                node = new(Kind.Binary, t.At, t.Text, node, Expr(power == 1 ? 1 : power + 1));
            }
        }
        return node;
    });

    private Syntax Atom()
    {
        var t = Here;
        if (Eat("!") || Eat("-"))
            return new(Kind.Unary, t.At, t.Text, Expr(8));
        if (Eat("("))
        { var expression = Expr(); Need(")"); return expression; }
        if (Eat("["))
            return new(Kind.List, t.At, "", Items("]", () => Expr()));
        var parallel = Eat("parallel");
        if (parallel && Eat("for"))
            return Iteration(t, true);
        if (parallel || Here.Text == "{")
        {
            Need("{");
            var keys = new List<string>();
            var parts = Items("}", () =>
            {
                var at = Here.At;
                var key = Unique(keys);
                keys.Add(key);
                if (!parallel && !Eat(":"))
                    return new Syntax(Kind.Read, at, key);
                if (parallel)
                    Need(":");
                return parallel && Here.Text == "{" ? Block() : Expr();
            });
            if (parallel && parts.Length == 0)
                throw Error("A parallel block needs at least one branch.");
            return new(parallel ? Kind.Parallel : Kind.Record, t.At, "", parts) { Keys = [.. keys] };
        }
        if (t.Text is "true" or "false" or "null" || t.Text[0] == '"')
        {
            Take();
            try
            {
                var kind = t.Text[0] == '"' ? "String" : t.Text == "null" ? "null" : "Bool";
                return new(Kind.Literal, t.At, kind) { Value = JsonNode.Parse(t.Text) };
            }
            catch (JsonException) { throw new ScriptError(t.At, "Invalid string escape."); }
        }
        if (char.IsAsciiDigit(t.Text[0]))
        {
            Take();
            var n = Lexer.Number(t);
            return new(Kind.Literal, t.At, n.IsDuration ? "Duration" : "Int")
                { Value = JsonValue.Create(n.Value), LiteralRange = (t.Offset, t.Text.Length) };
        }
        if (t.Text == "await")
            throw Error("Calls already wait. Remove 'await'.");
        var name = Name();
        if (!Eat("(")) return new(Kind.Read, t.At, name);
        var arguments = Items(")", () => Expr());
        return new(Kind.Call, t.At, name, arguments)
            { CallRange = (t.Offset, tokens[index - 1].Offset + 1) };
    }
}
