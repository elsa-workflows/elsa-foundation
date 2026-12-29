using System.Diagnostics;
using System.Reflection;
using Acornima;
using Elsa.Expressions.JavaScript.Core.Exceptions;
using Jint;
using Jint.Runtime;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>
/// Turns the engine's failures into <see cref="JavaScriptEvaluationException"/>, with positions in the author's source,
/// so no Jint or Acornima type crosses the evaluator contracts. A cancelled evaluation becomes an
/// <see cref="OperationCanceledException"/>.
/// </summary>
internal static class JavaScriptFailures
{
    /// <summary>
    /// The exception to throw for <paramref name="failure"/>, raised by the engine while <paramref name="code"/> ran or,
    /// when <paramref name="serializing"/>, while its result was serialized; or null to let it through: a cancellation,
    /// or the runtime running out of memory. Callers apply it only around engine calls, so their own checks keep their
    /// exception types.
    /// </summary>
    public static Exception? Translate(Exception failure, PreparedJavaScript.Code code, bool serializing, CancellationToken cancellationToken) => failure switch
    {
        ExecutionCanceledException => new OperationCanceledException(failure.Message, failure, cancellationToken),
        OperationCanceledException or OutOfMemoryException => null,
        JavaScriptException error => Runtime(error, Position(error, code, serializing)),
        // The statement, recursion and memory limits are Jint's own exceptions; its time limit raises TimeoutException,
        // and code the program builds with eval or new Function, nested deeper than the stack, stops the parser with
        // InsufficientExecutionStackException.
        JintException or TimeoutException or InsufficientExecutionStackException =>
            new JavaScriptEvaluationException($"JavaScript evaluation stopped: {failure.Message}", null, null, failure),
        // Jint's built-ins can also fail with plain .NET exceptions (String.prototype.normalize on half a surrogate pair
        // raises ArgumentException); those are the engine's failures too.
        _ => new JavaScriptEvaluationException($"JavaScript evaluation failed: {failure.Message}", null, null, failure)
    };

    /// <summary>
    /// As <see cref="Translate"/>, for an evaluator whose host functions and value bridge raise their own typed
    /// failures from inside an engine call (a refused write, an invalid completion, a result over a limit): the engine's
    /// failures are translated, and an exception the evaluator's own code raised passes through with its type.
    /// </summary>
    public static Exception? TranslateEngineFailure(Exception failure, PreparedJavaScript.Code code, bool serializing, CancellationToken cancellationToken) =>
        failure is JintException or ExecutionCanceledException or TimeoutException or InsufficientExecutionStackException || RaisedByEngine(failure)
            ? Translate(failure, code, serializing, cancellationToken)
            : null;

    /// <summary>
    /// Runs <paramref name="evaluation"/>, whose engine setup also runs under the request's token: a cancellation that
    /// stops the setup is reported as one that stops the program is.
    /// </summary>
    public static T Cancelling<T>(Func<T> evaluation, CancellationToken cancellationToken)
    {
        try
        {
            return evaluation();
        }
        catch (ExecutionCanceledException cancelled)
        {
            throw new OperationCanceledException(cancelled.Message, cancelled, cancellationToken);
        }
    }

    // A plain .NET exception is the engine's when the engine made the call that failed: the innermost frame outside the
    // .NET runtime's own libraries is Jint's or its parser's (String.prototype.normalize calling string.Normalize).
    private static bool RaisedByEngine(Exception failure)
    {
        if (failure is OperationCanceledException or OutOfMemoryException) return false;
        foreach (var frame in new StackTrace(failure).GetFrames())
        {
            if (frame.GetMethod()?.DeclaringType?.Assembly is not { } assembly || IsRuntimeLibrary(assembly)) continue;
            return assembly == typeof(Engine).Assembly || assembly == typeof(ParseErrorException).Assembly;
        }

        return false;
    }

    private static bool IsRuntimeLibrary(Assembly assembly) =>
        assembly == typeof(object).Assembly || assembly.GetName().Name is { } name && name.StartsWith("System.", StringComparison.Ordinal);

    /// <summary>
    /// The runtime position of <paramref name="error"/> in the author's source, if it has one there. Code the program
    /// builds with <c>eval</c> or <c>new Function</c> has positions in its own text and another source name, so an
    /// error inside it has none. Nor has an error raised while the result is serialized: Jint stamps an error the
    /// serializer raises itself (a cycle, a BigInt) with the last node the program ran, which can be a getter that has
    /// already returned, so that position would point at unrelated code.
    /// </summary>
    public static (int Line, int Column)? Position(JavaScriptException error, PreparedJavaScript.Code code, bool serializing) =>
        !serializing &&
        error.Location.Start.Line > 0 &&
        StringComparer.Ordinal.Equals(error.Location.SourceFile, code.Script.Program?.Location.SourceFile)
            ? code.Frame.Locate(code.Source, error.Location.Start.Line, error.Location.Start.Column)
            : null;

    /// <summary>
    /// A syntax error for <paramref name="source"/>, positioned by the parser error in <paramref name="parsed"/> (the
    /// error itself or the inner exception of Jint's preparation error). <paramref name="original"/> is the inner
    /// exception when the position came from a second parse. A failure that carries no parser error, such as Jint's
    /// nesting limit, is reported without a position.
    /// </summary>
    public static JavaScriptEvaluationException Syntax(Exception parsed, string source, SourceFrame frame, Exception? original = null)
    {
        var failure = original ?? parsed;
        if ((parsed as ParseErrorException ?? parsed.InnerException as ParseErrorException) is not { } parse)
            return new($"JavaScript could not be parsed: {parsed.GetBaseException().Message}", null, null, failure);

        var position = parse.LineNumber > 0 ? frame.Locate(source, parse.LineNumber, parse.Column) : null;
        return new(Message("JavaScript syntax error", position, parse.Description), position?.Line, position?.Column, failure);
    }

    private static JavaScriptEvaluationException Runtime(JavaScriptException error, (int Line, int Column)? position) =>
        new(Message("JavaScript error", position, error.Message), position?.Line, position?.Column, error);

    private static string Message(string kind, (int Line, int Column)? position, string detail) => position is { } at
        ? $"{kind} at line {at.Line}, column {at.Column}: {detail}"
        : $"{kind}: {detail}";
}
