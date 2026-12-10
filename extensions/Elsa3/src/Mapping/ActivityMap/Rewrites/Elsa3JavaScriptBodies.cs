using Acornima;
using Acornima.Ast;

namespace Elsa3.Mapping.ActivityMap.Rewrites;

/// <summary>
/// Elsa 3 JavaScript sources the converter composes into a larger script (spec 1246, spec 1250). Elsa 3 used a script's
/// completion value, so a source becomes the body of a function returning that value.
/// </summary>
internal static class Elsa3JavaScriptBodies
{
    /// <summary>
    /// The source as the body of a function returning Elsa 3's value: its last expression gets a <c>return</c>; a trailing
    /// <c>return</c> stays. Any other trailing statement could carry a completion value a return cannot reproduce, as the
    /// expression rewriter refuses it (spec 247 research R-1). An empty script returns nothing (<c>undefined</c>).
    /// </summary>
    public static bool TryReturningBody(string source, out string? body, out string reason)
    {
        body = null;
        Script parsed;
        try
        {
            parsed = new Parser(new ParserOptions { AllowReturnOutsideFunction = true }).ParseScript(source);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            reason = "could not be parsed as JavaScript";
            return false;
        }

        reason = string.Empty;
        switch (parsed.Body.Count == 0 ? null : parsed.Body[^1])
        {
            case null:
                body = "return undefined;";
                return true;
            case ReturnStatement:
                body = source;
                return true;
            case ExpressionStatement last:
                body = source[..last.Start] + "return " + source[last.Start..];
                return true;
            default:
                reason = "ends with a statement, such as an if or a loop, rather than with its value or a return";
                return false;
        }
    }
}
