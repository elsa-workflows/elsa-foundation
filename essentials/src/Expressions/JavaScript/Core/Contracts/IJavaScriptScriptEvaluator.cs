using System.Text.Json;
using Elsa.Expressions.JavaScript.Core.Exceptions;

namespace Elsa.Expressions.JavaScript.Core.Contracts;

/// <summary>
/// Executes a stateful JavaScript program with one explicit immutable argument document. This is an
/// activity service, not an input-binding expression context, and exposes no workflow value writer.
/// </summary>
public interface IJavaScriptScriptEvaluator
{
    /// <summary>Runs the program in <paramref name="request"/> and returns its return value as JSON, or null for none.</summary>
    /// <exception cref="JavaScriptEvaluationException">
    /// The program failed to parse, threw, or exceeded the time, statement, recursion or memory limit. Positions refer
    /// to the program as written.
    /// </exception>
    /// <exception cref="OperationCanceledException">The request's cancellation token was cancelled.</exception>
    ValueTask<JsonElement?> EvaluateAsync(JavaScriptScriptEvaluationRequest request);
}

/// <summary>A complete, immutable request for one transient script-activity attempt.</summary>
public sealed class JavaScriptScriptEvaluationRequest
{
    public JavaScriptScriptEvaluationRequest(
        string source,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (arguments.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("JavaScript activity arguments must be one JSON object.", nameof(arguments));

        Source = source;
        Arguments = arguments.Clone();
        CancellationToken = cancellationToken;
    }

    public string Source { get; }
    public JsonElement Arguments { get; }
    public CancellationToken CancellationToken { get; }
}
