using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Acornima;
using Acornima.Ast;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Expressions.JavaScript.Jint.Options;
using Jint;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>One loaded library (spec 1252): parsed and checked once, bound into every evaluation's engine.</summary>
/// <param name="Namespace">The namespace its functions are called under.</param>
/// <param name="Source">Where the text came from: the configured path, or <c>inline</c>. Never the text.</param>
/// <param name="Hash">SHA-256 of the text's UTF-8 bytes, lower-case hex (FR-015).</param>
/// <param name="Functions">The names of its top-level functions, in source order.</param>
/// <param name="Prepared">The parsed form that yields the functions; null when the library declares none.</param>
/// <param name="QualifiedCalls">The <c>root.member</c> names the library reads from a root it does not declare, with their lines.</param>
internal sealed record JavaScriptLibrary(
    string Namespace,
    string Source,
    string Hash,
    IReadOnlyList<string> Functions,
    Prepared<Script>? Prepared,
    IReadOnlyList<(string Name, int Line)> QualifiedCalls)
{
    /// <summary>How a message names the library: its namespace and where it came from.</summary>
    public string Label => $"JavaScript library '{Namespace}' ({Source})";
}

/// <summary>
/// The operator-supplied JavaScript libraries of a host (spec 1252). Loading reads, parses and checks each entry once
/// and fails with a message naming the entry and the cause (FR-013); nothing is read or parsed again per evaluation
/// (FR-003, FR-017). Each library function is also a <see cref="JavaScriptHostFunctionDeclaration"/>, so everything that
/// consumes the registered function names sees it like any registered function (FR-018).
/// </summary>
internal sealed class JavaScriptLibraries
{
    public static JavaScriptLibraries Empty { get; } = new([]);

    private readonly Dictionary<string, JavaScriptLibrary> _byFunction = new(StringComparer.Ordinal);
    private readonly HashSet<JavaScriptHostFunctionDeclaration> _declarations = new(ReferenceEqualityComparer.Instance);

    private JavaScriptLibraries(IReadOnlyList<JavaScriptLibrary> all)
    {
        All = all;
        var declarations = new List<JavaScriptHostFunctionDeclaration>();
        foreach (var library in all)
        {
            foreach (var function in library.Functions)
            {
                var name = $"{library.Namespace}.{function}";
                if (_byFunction.TryGetValue(name, out var other))
                    throw new InvalidOperationException(
                        $"{library.Label} declares function '{name}', which {other.Label} also declares. Each function name can be declared once.");
                _byFunction.Add(name, library);
                var declaration = new JavaScriptHostFunctionDeclaration(name, RunsInTheScriptEngine);
                _declarations.Add(declaration);
                declarations.Add(declaration);
            }
        }

        Declarations = declarations;
    }

    public IReadOnlyList<JavaScriptLibrary> All { get; }

    /// <summary>One declaration per library function, named <c>&lt;namespace&gt;.&lt;function&gt;</c>.</summary>
    public IReadOnlyList<JavaScriptHostFunctionDeclaration> Declarations { get; }

    /// <summary>Whether <paramref name="declaration"/> is one of <see cref="Declarations"/>.</summary>
    public bool Owns(JavaScriptHostFunctionDeclaration declaration) => _declarations.Contains(declaration);

    /// <summary>The library that declares the function <paramref name="fullName"/>, if one does.</summary>
    public bool TryGetLibrary(string fullName, out JavaScriptLibrary library) => _byFunction.TryGetValue(fullName, out library!);

    // A library function is JavaScript bound into the evaluation's own engine (FR-010); the engine never calls this.
    private static JsonElement RunsInTheScriptEngine(JavaScriptHostFunctionCall call) =>
        throw new InvalidOperationException("A JavaScript library function runs in the script's engine; it has no .NET implementation.");

    /// <summary>Reads, parses and checks every entry. A relative path resolves against <paramref name="baseDirectory"/>, by default the application's base directory.</summary>
    public static JavaScriptLibraries Load(IEnumerable<JavaScriptLibraryOptions>? entries, string? baseDirectory = null)
    {
        var loaded = new List<JavaScriptLibrary>();
        var index = 0;
        foreach (var entry in entries ?? [])
        {
            loaded.Add(LoadEntry(entry, index, baseDirectory ?? AppContext.BaseDirectory));
            index++;
        }

        return loaded.Count == 0 ? Empty : new JavaScriptLibraries(loaded);
    }

    private static JavaScriptLibrary LoadEntry(JavaScriptLibraryOptions? entry, int index, string baseDirectory)
    {
        var position = $"JavaScript library entry {index + 1}";
        if (entry is null)
            throw new InvalidOperationException($"{position} is empty. Give it a namespace and a path or a text.");
        var @namespace = entry.Namespace?.Trim();
        if (string.IsNullOrEmpty(@namespace))
            throw new InvalidOperationException($"{position} has no namespace. Give it one, such as 'acme'; its functions are then called as 'acme.<function>'.");
        if (!IsIdentifier(@namespace))
            throw new InvalidOperationException($"{position} has the namespace '{@namespace}', which is not a JavaScript identifier.");
        if (JavaScriptHostFunctions.IsReservedRoot(@namespace))
            throw new InvalidOperationException(
                $"{position} uses the reserved name '{@namespace}' as its namespace. Read roots, built-in function names and JavaScript globals cannot be namespaces.");

        var hasPath = !string.IsNullOrWhiteSpace(entry.Path);
        var hasText = entry.Text is not null;
        if (hasPath == hasText)
            throw new InvalidOperationException(hasPath
                ? $"JavaScript library '{@namespace}' has both a path and a text. Give it one of the two."
                : $"JavaScript library '{@namespace}' has no source. Give it a path or a text.");

        var source = hasPath ? entry.Path!.Trim() : $"inline, entry {index + 1}";
        var label = $"JavaScript library '{@namespace}' ({source})";
        var text = hasPath ? Read(label, source, baseDirectory) : entry.Text!;

        Script script;
        try
        {
            script = new Parser().ParseScript(text, strict: true);
        }
        catch (ParseErrorException exception)
        {
            // The parser's own message quotes the text it stopped at; the position is enough to find it (FR-013, FR-016).
            throw new InvalidOperationException(
                $"{label} does not parse as strict-mode JavaScript: syntax error on line {exception.LineNumber}, column {exception.Column + 1}.");
        }

        var functions = new List<string>();
        var prologue = true;
        foreach (var statement in script.Body)
        {
            switch (statement)
            {
                case FunctionDeclaration { Id: { } id }:
                    prologue = false;
                    if (functions.Contains(id.Name, StringComparer.Ordinal))
                        throw new InvalidOperationException($"{label} declares function '{id.Name}' more than once (line {Line(statement)}). Each function name can be declared once.");
                    // The naming rule of every installed function (spec 1223 FR-027), checked here so the message names the library.
                    if (!IsIdentifier(id.Name))
                        throw new InvalidOperationException(
                            $"{label} declares a function on line {Line(statement)} whose name cannot be used: a library function's name holds letters, digits, '_' and '$' only.");
                    functions.Add(id.Name);
                    break;
                case EmptyStatement:
                    break;
                // A directive such as "use strict" runs nothing.
                case ExpressionStatement { Expression: Literal { Value: string } } when prologue:
                    break;
                default:
                    throw new InvalidOperationException(
                        $"{label} has {Kind(statement)} at its top level (line {Line(statement)}). A library holds function declarations only; move the statement into a function.");
            }
        }

        var scopes = JavaScriptLibraryScopes.Analyze(script, functions);
        if (scopes.ForbiddenReference is { } forbidden)
            throw new InvalidOperationException(
                $"{label} names '{forbidden.Name}' on line {forbidden.Line}. A library function cannot read workflow state itself; pass the value as an argument.");
        if (scopes.UndeclaredWrite is { } write)
            throw new InvalidOperationException(
                $"{label} assigns to '{write.Name}' on line {write.Line}, which nothing declares. A library runs in strict mode; declare the name with let, const or var.");

        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        // The wrapper starts on the text's first line, so a position in an error is the library's own. The functions
        // see each other by their bare names through the wrapper's scope (FR-008); only the returned ones are exported.
        Prepared<Script>? prepared = null;
        try
        {
            if (functions.Count > 0)
                prepared = Engine.PrepareScript(
                    $"(function(){{\"use strict\";{text}\nreturn {{{string.Join(",", functions.Select(name => $"{name}:{name}"))}}};}})()",
                    strict: true);
        }
        catch (Exception exception) when (exception is ParseErrorException or ScriptPreparationException)
        {
            // A text that parses on its own but not inside a function: a first line that is a comment only at the very
            // start of a file (a hashbang, an HTML-style comment).
            throw new InvalidOperationException(
                $"{label} cannot be used as a library: its text is valid only as a whole script file. Remove a first line starting with '#!' or '-->'.");
        }
        return new JavaScriptLibrary(@namespace, source, hash, functions, prepared, scopes.QualifiedReads);
    }

    private static string Read(string label, string path, string baseDirectory)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path, baseDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidOperationException($"{label} has a path that is not valid: {exception.Message}", exception);
        }

        if (!File.Exists(full))
            throw new InvalidOperationException($"{label} was not found at '{full}'. A relative path resolves against the application's base directory.");
        try
        {
            return File.ReadAllText(full, Encoding.UTF8);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"{label} could not be read from '{full}': {exception.Message}", exception);
        }
    }

    private static int Line(Node node) => node.Location.Start.Line;

    // The kind of a statement in plain words, never its text: "a variable declaration", "an expression statement".
    private static string Kind(Node node)
    {
        var words = new StringBuilder();
        foreach (var character in node.Type.ToString())
        {
            if (char.IsUpper(character) && words.Length > 0)
                words.Append(' ');
            words.Append(char.ToLowerInvariant(character));
        }

        return ("aeiou".Contains(words[0], StringComparison.Ordinal) ? "an " : "a ") + words;
    }

    private static bool IsIdentifier(string value) =>
        value.Length > 0 && (char.IsLetter(value[0]) || value[0] is '_' or '$') &&
        value.Skip(1).All(character => char.IsLetterOrDigit(character) || character is '_' or '$');
}
