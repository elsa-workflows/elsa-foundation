using System.Runtime.CompilerServices;
using Acornima;
using Acornima.Ast;
using Elsa.Expressions.JavaScript.Core.Exceptions;
using Elsa.Expressions.JavaScript.Services;
using Jint;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>Immutable syntax only; each evaluation still constructs its own isolated engine.</summary>
internal static class PreparedJavaScript
{
    // Ephemeron ownership releases a tree that references its source after the last owning source
    // becomes unreachable, whether an executable binding or a freshly hydrated script input.
    // Separate tables preserve binding completion values versus script-activity return semantics.
    private static readonly ConditionalWeakTable<string, Code> Bindings = new();
    private static readonly ConditionalWeakTable<string, Code> Scripts = new();
    private const int ScriptIndexCapacity = 256;
    private static readonly object ScriptIndexGate = new();
    private static readonly Dictionary<(int Hash, int Length), WeakReference<Code>> ScriptIndex = new();
    private static readonly Queue<(int Hash, int Length)> ScriptIndexOrder = new();

    // Where the author's source sits in the text the engine parses, so failures report positions in what they wrote.
    // A script is wrapped as "use strict"; (() => { <source>\n})() and an expression binding as (\n<source>\n).
    private const string ScriptPrefix = "\"use strict\"; (() => { ";
    private static readonly SourceFrame ScriptFrame = new(LinesBefore: 0, ColumnsBefore: ScriptPrefix.Length);
    private static readonly SourceFrame ExpressionFrame = new(LinesBefore: 1, ColumnsBefore: 0);

    /// <exception cref="JavaScriptEvaluationException">The binding does not parse.</exception>
    public static Code Binding(string source) => Bindings.GetValue(source, static text =>
    {
        bool expression;
        try
        {
            expression = JavaScriptBindingSyntax.IsExpression(text);
        }
        catch (Exception failure) when (failure is ParseErrorException or InsufficientExecutionStackException)
        {
            // The parser gives up on input nested too deeply for the thread's stack; that is no syntax error, but it
            // still must not leave the evaluator as a raw exception.
            throw JavaScriptFailures.Syntax(failure, text, SourceFrame.None);
        }

        var frame = expression ? ExpressionFrame : SourceFrame.None;
        try
        {
            return new Code(Engine.PrepareScript(expression ? $"(\n{text}\n)" : text, strict: true,
                options: StatementBodyOptions(allowReturn: !expression)), text, frame);
        }
        catch (ScriptPreparationException failure)
        {
            throw JavaScriptFailures.Syntax(failure, text, frame);
        }
    });

    /// <exception cref="JavaScriptEvaluationException">The script does not parse.</exception>
    public static Code Script(string source) => Scripts.GetValue(source, PrepareScript);

    private static Code PrepareScript(string source)
    {
        // Hydration decodes a fresh string per activation. A bounded hash-only index lets equal
        // content find an existing preparation without retaining code/source after its owners die.
        // Hash collisions only cause misses: every hit must compare the complete source ordinally.
        var key = (source.GetHashCode(StringComparison.Ordinal), source.Length);
        lock (ScriptIndexGate)
        {
            if (ScriptIndex.TryGetValue(key, out var reference) && reference.TryGetTarget(out var hit) &&
                StringComparer.Ordinal.Equals(hit.Source, source))
                return hit;
        }

        Code prepared;
        try
        {
            prepared = new Code(Engine.PrepareScript($"{ScriptPrefix}{source}\n}})()"), source, ScriptFrame);
        }
        catch (ScriptPreparationException failure)
        {
            throw ScriptSyntax(source, failure);
        }

        lock (ScriptIndexGate)
        {
            if (ScriptIndex.TryGetValue(key, out var reference) && reference.TryGetTarget(out var hit) &&
                StringComparer.Ordinal.Equals(hit.Source, source))
                return hit;
            if (!ScriptIndex.ContainsKey(key))
            {
                if (ScriptIndex.Count == ScriptIndexCapacity)
                    ScriptIndex.Remove(ScriptIndexOrder.Dequeue());
                ScriptIndexOrder.Enqueue(key);
            }
            ScriptIndex[key] = new WeakReference<Code>(prepared);
        }
        return prepared;
    }

    private static JavaScriptEvaluationException ScriptSyntax(string source, ScriptPreparationException failure)
    {
        // The wrapper's own tokens can be what fails: an unclosed brace meets the closing "})()", and the parser names a
        // token the author never wrote, past the end of their source. Parsing the source as written, as a statement body
        // with a top-level return, reports the error the way the author sees it. Only a failing script pays for it.
        // When that parse fails for another reason (Jint's nesting limit, a stack too shallow for the nesting), or
        // succeeds, the original failure is reported instead.
        try
        {
            Engine.PrepareScript(source, strict: true, options: StatementBodyOptions(allowReturn: true));
        }
        catch (ScriptPreparationException own)
        {
            if (own.InnerException is ParseErrorException)
                return JavaScriptFailures.Syntax(own, source, SourceFrame.None, failure);
        }

        return JavaScriptFailures.Syntax(failure, source, ScriptFrame);
    }

    private static ScriptPreparationOptions StatementBodyOptions(bool allowReturn) => new()
    {
        ParsingOptions = new() { AllowReturnOutsideFunction = allowReturn }
    };

    /// <summary>A prepared script and where its author's source sits in the text the engine parsed.</summary>
    internal sealed record Code(Prepared<Script> Script, string Source, SourceFrame Frame);
}

/// <summary>
/// Where an author's source sits in the text an engine parses: whole lines before it, and characters before its first
/// line. Maps an engine position back to a one-based position in the source.
/// </summary>
internal readonly record struct SourceFrame(int LinesBefore, int ColumnsBefore)
{
    public static readonly SourceFrame None = new(0, 0);

    /// <summary>
    /// Maps a one-based line and zero-based column in the parsed text to a one-based line and column in
    /// <paramref name="source"/>, or null when the position lies in the text around it.
    /// </summary>
    public (int Line, int Column)? Locate(string source, int line, int column)
    {
        line -= LinesBefore;
        if (line == 1)
            column -= ColumnsBefore;
        return line < 1 || column < 0 || line > LineCount(source) ? null : (line, column + 1);
    }

    // JavaScript ends a line at CR LF, LF, CR, LINE SEPARATOR and PARAGRAPH SEPARATOR, as the parser counts them.
    private static int LineCount(string source)
    {
        var lines = 1;
        for (var i = 0; i < source.Length; i++)
        {
            switch (source[i])
            {
                case '\r':
                    if (i + 1 < source.Length && source[i + 1] == '\n')
                        i++;
                    lines++;
                    break;
                case '\n' or '\u2028' or '\u2029':
                    lines++;
                    break;
            }
        }
        return lines;
    }
}
