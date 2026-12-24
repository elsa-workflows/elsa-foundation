using System.Text;

namespace ElsaScript;

public sealed partial class LanguageService
{
    // Keep source line breaks (including the one after a bare return), comments and literal spelling.
    // Replace only whitespace between lexer tokens. Formatting is an explicit, undoable operation.
    public string Format(string source)
    {
        Script.Compile(source, catalog);
        var writer = new StringBuilder(source.Length);
        var tokens = Lexer.Scan(source, true);
        int depth = 0, end = 0;
        var last = "";
        bool unary = false;
        foreach (var t in tokens.Take(tokens.Count - 1))
        {
            var gap = source.AsSpan(end, t.Offset - end);
            var s = t.Text;
            var close = s is "}" or "]" or ")";
            if (close) depth--;
            var multiline = gap.Contains('\n');
            if (multiline || last == "")
            {
                foreach (var c in gap)
                    if (c is '\r' or '\n') writer.Append(c);
                writer.Append(' ', 4 * depth);
            }
            else if (!unary && s is not ("," or ";" or ":" or "." or ")" or "]" or "?") &&
                last is not ("." or "@" or "(" or "[" or "!") &&
                !(s == "(" && Identifier(last) && !Keywords.Contains(last)) &&
                !(s == "[" && (Identifier(last) && !Keywords.Contains(last) || last is ")" or "]")) &&
                !(s == "}" && last == "{"))
                writer.Append(' ');
            unary = s == "-" && (last is "(" or "[" or ":" or "," or "=" or "return" or "!" or "+" or "-" or "*" or "/");
            if (s is "{" or "[" or "(") depth++;
            writer.Append(s);
            last = s;
            end = t.Offset + s.Length;
        }
        foreach (var c in source.AsSpan(end))
            if (c is '\r' or '\n') writer.Append(c);
        var formatted = writer.ToString();
        if (!Lexer.Scan(formatted, true).Select(t => t.Text).SequenceEqual(tokens.Select(t => t.Text)))
            throw new InvalidOperationException("Formatting would change source tokens.");
        Script.Compile(formatted, catalog);
        return formatted;
    }
}
