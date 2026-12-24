namespace ElsaScript;

public sealed record SpanInfo(int From, int To, string Kind);
public sealed record Suggestion(string Label, string Kind, string Detail, string Documentation = "");
public sealed record CallHint(string Label, string? Parameter, string Documentation);
public sealed record LanguageInfo(int From, int To, Suggestion[] Items, string? Hover, int? Definition, CallHint? Signature);
internal sealed class CursorProbe(Location at, Location? enclosingCall)
{
    internal Location At => at;
    internal Location? EnclosingCall => enclosingCall;
    internal Dictionary<string, (Shape Type, Location Declaration)>? Bindings;
    internal Shape? Receiver;
    internal Shape? Type;
}

/// <summary>Source offsets count UTF-16 code units. No dependency on Studio, the host or a particular editor.</summary>
public sealed partial class LanguageService(Catalog catalog)
{
    private static readonly string[] Keywords = ["workflow", "const", "let", "if", "else", "for", "of", "while", "do",
        "return", "break", "continue", "parallel", "limit", "try", "catch", "throw", "true", "false", "null"];
    private static bool Comment(string s) => s.StartsWith("//", StringComparison.Ordinal) || s.StartsWith("/*", StringComparison.Ordinal);
    private static bool Identifier(string s) => s.Length > 0 && (char.IsAsciiLetter(s[0]) || s[0] == '_');
    private static string Show(Shape s) => s is { Name: "Record", Fields: { } fields }
        ? "{ " + string.Join(", ", fields.Select(f => $"{f.Key}: {f.Value}")) + " }" : s.ToString();

    public SpanInfo[] Highlight(string source)
    {
        var tokens = Lexer.Scan(source, true);
        var marks = new List<SpanInfo>();
        string last = "";
        for (var i = 0; i < tokens.Count - 1; i++)
        {
            var t = tokens[i];
            var s = t.Text;
            var kind = s switch
            {
                _ when Comment(s) => "comment",
                _ when s[0] == '"' => "string",
                _ when char.IsAsciiDigit(s[0]) => char.IsAsciiDigit(s[^1]) ? "number" : "duration",
                _ when s == "@" || last == "@" => "annotation",
                _ when Keywords.Contains(s) => "keyword",
                _ when !Identifier(s) => null,
                _ when last == "." => "field",
                _ when tokens[i + 1].Text == "(" => "call",
                _ when catalog.Types.ContainsKey(s) => "type",
                _ => null
            };
            if (kind != null) marks.Add(new(t.Offset, t.Offset + s.Length, kind));
            if (kind != "comment") last = s;
        }
        return [.. marks];
    }

    public static SpanInfo Diagnostic(string source, Location at)
    {
        if (source.Length > 256000) return new(256000, source.Length, "error");
        var tokens = Lexer.Scan(source, true);
        var i = tokens.FindIndex(t => t.At == at);
        if (i < 0 || tokens[i].Text == "<end>") return new(Math.Max(0, source.Length - 1), source.Length, "error");
        if (tokens[i].Text == "." && Identifier(tokens[i + 1].Text)) i++;
        var token = tokens[i];
        return new(token.Offset, token.Offset + token.Text.Length, "error");
    }

    public LanguageInfo Query(string source, int position)
    {
        if (position < 0 || position > source.Length) throw new ArgumentOutOfRangeException(nameof(position));
        var all = Lexer.Scan(source, true);
        var tokens = all.Where(t => !Comment(t.Text)).ToList();
        var word = tokens.FindIndex(t => t.Offset <= position && t.Offset + t.Text.Length >= position && Identifier(t.Text));
        var start = word < 0 ? position : tokens[word].Offset;
        var end = word < 0 ? position : start + tokens[word].Text.Length;
        var name = word < 0 ? "" : tokens[word].Text;
        int previous = tokens.FindLastIndex(t => t.Offset < start);
        var prev = previous < 0 ? "" : tokens[previous].Text;
        var member = prev == ".";
        var at = member ? tokens[previous].At : word >= 0 ? tokens[word].At : LocationAt(source, position);
        var enclosing = EnclosingCall(tokens, position);
        var probe = new CursorProbe(at, enclosing?.At);
        Dictionary<string, Definition> defs = [];
        Script? script = null;
        var inside = all.FindLast(t => t.Offset < position);
        bool inComment = inside.Text != null && Comment(inside.Text) &&
            (position < inside.Offset + inside.Text.Length || inside.Text.StartsWith("//") && position == inside.Offset + inside.Text.Length);
        if (inComment) return new(start, end, [], null, null, null);

        // Query the real checker on a disposable draft. An incomplete member is an unknown field,
        // so the checker still supplies its receiver before rejecting the placeholder.
        foreach (var draft in Drafts(source, start, end, tokens, member))
        {
            try
            {
                defs = new Parser(draft).Parse();
                script = new Checker(defs, catalog, probe).Check();
            }
            catch (ScriptError) { /* The probe survives the first diagnostic. */ }
            if (probe.Bindings != null || script != null && word >= 0) break;
        }
        var signatures = new Dictionary<string, Signature>(catalog.Calls);
        var help = new Dictionary<string, CallHelp>(catalog.Help);
        foreach (var (key, def) in defs)
        {
            signatures[key] = script?.Signatures[key] ?? new(def.Result ?? new("inferred"), [.. def.Parameters.Values]);
            help[key] = new([.. def.Parameters.Keys], "Workflow in this file.", "ElsaScript");
        }

        string Describe(string key)
        {
            var sig = signatures[key];
            var labels = help.GetValueOrDefault(key)?.Parameters;
            var args = sig.Inputs.Select((s, i) => $"{labels?.ElementAtOrDefault(i) ?? $"arg{i + 1}"}: {Show(s)}");
            return $"{key}({string.Join(", ", args)}) → {Show(sig.Result)}";
        }
        string Docs(string key) => help.TryGetValue(key, out var h) ? $"{h.Documentation} · {h.Origin}" : "Activity";
        var items = new List<Suggestion>();
        string? hover = null;
        int? definition = null;
        if (member)
        {
            if (probe.Receiver is { Optional: false } receiver)
            {
                if (receiver.Element != null) items.Add(new("length", "property", "Int"));
                if (receiver.Fields != null)
                    foreach (var (key, field) in receiver.Fields)
                        items.Add(new(key, "property", Show(field)));
                if (probe.Type != null) hover = $"{name}: {Show(probe.Type)}";
            }
        }
        else if (prev == "@")
            items.AddRange([new("id", "keyword", "Stable workflow identifier"), new("version", "keyword", "Optional semantic version")]);
        else
        {
            if (probe.Bindings != null)
                foreach (var (key, local) in probe.Bindings)
                {
                    items.Add(new(key, "variable", Show(local.Type)));
                    if (key == name)
                    {
                        hover = $"{name}: {Show(local.Type)}";
                        definition = Declared(tokens, local.Declaration, name);
                    }
                }
            foreach (var key in signatures.Keys)
                items.Add(new(key, "function", Describe(key), Docs(key)));
            items.Add(new("values", "function", "values(record) → list", "Collect the fields of a homogeneous record in order."));
            foreach (var key in Keywords) items.Add(new(key, "keyword", "ElsaScript"));
            if (prev == ":" || catalog.Types.ContainsKey(name))
                foreach (var key in catalog.Types.Keys) items.Add(new(key, "type", "Type"));
            if (signatures.ContainsKey(name) && (hover == null || tokens[word + 1].Text == "("))
            {
                hover = Describe(name) + "\n" + Docs(name);
                definition = defs.TryGetValue(name, out var d) ? Declared(tokens, d.At, name) : null;
            }
            else if (catalog.Types.TryGetValue(name, out var t))
                hover = t.Fields == null ? Show(t) : $"{name} {Show(Shape.Record(t.Fields))}";
        }
        CallHint? hint = null;
        if (enclosing is { } call && signatures.ContainsKey(call.Key))
        {
            var label = help.GetValueOrDefault(call.Key)?.Parameters.ElementAtOrDefault(call.Argument);
            hint = new(Describe(call.Key), label, Docs(call.Key));
            if (signatures[call.Key].Inputs.ElementAtOrDefault(call.Argument) is { Fields: { } options } && prev is "{" or ",")
                items.InsertRange(0, options.Select(p => new Suggestion(p.Key, "property", Show(p.Value))));
        }
        if (inside.Text?.StartsWith('"') == true && position < inside.Offset + inside.Text.Length) items.Clear();
        return new(start, end, [.. items], hover, definition, hint);
    }

    private static int? Declared(List<Token> tokens, Location at, string key)
    {
        var index = tokens.FindIndex(t => t.At == at);
        if (index < 0) return null;
        if (tokens[index].Text == "try")
            index = tokens.FindIndex(index, t => t.Text == "catch");
        if (index < 0) return null;
        for (int i = index + 1; i < tokens.Count; i++)
            if (tokens[i].Text == key) return tokens[i].Offset;
        return null;
    }

    private static Location LocationAt(string source, int position)
    {
        var before = source.AsSpan(0, position);
        return new(1 + before.Count('\n'), position - before.LastIndexOf('\n'));
    }

    private static (string Key, int Argument, Location At)? EnclosingCall(List<Token> tokens, int position)
    {
        int depth = 0, index = 0;
        for (var i = tokens.FindLastIndex(t => t.Offset < position); i > 0; i--)
            switch (tokens[i].Text)
            {
                case ")" or "]" or "}": depth++; break;
                case "(" when depth == 0 && Identifier(tokens[i - 1].Text):
                    if (i > 1 && tokens[i - 2].Text == "workflow") return null;
                    return (tokens[i - 1].Text, index, tokens[i - 1].At);
                case "(" or "[" or "{":
                    if (depth == 0) index = 0;
                    else depth--;
                    break;
                case "," when depth == 0: index++; break;
            }
        return null;
    }

    private static IEnumerable<string> Drafts(string source, int start, int end, List<Token> tokens, bool member)
    {
        yield return source;
        var replacement = member || source.AsSpan(end).TrimStart().StartsWith("(") ? "__cursor" : "__cursor()";
        yield return source[..start] + replacement + source[end..];
        var stack = new Stack<string>();
        foreach (var t in tokens.TakeWhile(t => t.Offset < start))
        {
            if (t.Text is "{" or "(" or "[") stack.Push(t.Text switch { "{" => "}", "(" => ")", _ => "]" });
            else if (t.Text is "}" or ")" or "]" && stack.Count > 0) stack.Pop();
        }
        var next = tokens.Find(t => t.Offset > end && t.Text == "workflow");
        yield return source[..start] + replacement + string.Concat(stack) + "\n" + (next.Text == null ? "" : source[next.Offset..]);
    }
}
