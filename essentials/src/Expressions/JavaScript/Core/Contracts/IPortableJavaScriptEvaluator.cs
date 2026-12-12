using System.Text.Json;
using Elsa.Expressions.Core.Models;

namespace Elsa.Expressions.JavaScript.Core.Contracts;

/// <summary>
/// Evaluates the isolated JavaScript binding surface from one immutable, explicitly parameterized request.
/// </summary>
public interface IPortableJavaScriptEvaluator
{
    /// <summary>Evaluates the expression in <paramref name="request"/> and returns its result as JSON.</summary>
    /// <exception cref="Elsa.Expressions.JavaScript.Core.Exceptions.JavaScriptEvaluationException">
    /// The expression failed to parse, threw, or exceeded the time, statement, recursion or memory limit. Positions refer
    /// to the expression as written.
    /// </exception>
    /// <exception cref="OperationCanceledException">The request's cancellation token was cancelled.</exception>
    ValueTask<JsonElement> EvaluateAsync(ExpressionEvaluationRequest request);
}
