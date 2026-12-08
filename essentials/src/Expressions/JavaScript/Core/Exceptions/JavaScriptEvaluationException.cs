namespace Elsa.Expressions.JavaScript.Core.Exceptions;

/// <summary>
/// Raised when JavaScript fails to parse, throws while it runs or while its result is serialized, or exceeds the
/// evaluator's time, statement, recursion or memory limit. The engine's own error is the inner exception. Limits on the
/// size of the arguments or of the result are checked outside the engine and raise <see cref="InvalidOperationException"/>.
/// </summary>
/// <remarks>
/// <see cref="Line"/> and <see cref="Column"/> are one-based positions in the source the author wrote, not in the text
/// the evaluator wraps around it. They are <see langword="null"/> when the failure has no position in that source.
/// </remarks>
public class JavaScriptEvaluationException(string message, int? line, int? column, Exception innerException)
    : InvalidOperationException(message, innerException)
{
    /// <summary>The one-based line of the failure in the author's source, if it has one.</summary>
    public int? Line { get; } = line;

    /// <summary>The one-based column of the failure in the author's source, if it has one.</summary>
    public int? Column { get; } = column;
}
