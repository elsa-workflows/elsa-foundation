using System.Text.Json;
using System.Text.RegularExpressions;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Expressions.JavaScript.Core.Exceptions;
using Elsa.Expressions.JavaScript.Jint.Options;
using Jint;
using Jint.Native;
using Jint.Runtime;
using Microsoft.Extensions.Options;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>
/// Executes portable binding expressions in a fresh, closed Jint engine. It intentionally does not use
/// the legacy engine configurator, event, preprocessor, host-function, or CLR-access pipelines.
/// </summary>
internal sealed class JintPortableJavaScriptEvaluator(IOptions<FeatureOptions> featureOptions) : IPortableJavaScriptEvaluator
{
    /// <summary>
    /// Ambient capabilities that <see cref="IsolatedJintEngine.DisableAmbientCapabilities"/> strips from the
    /// deterministic binding sandbox. Referencing any of them (e.g. <c>new Date()</c>, <c>Math.random()</c>)
    /// makes the engine throw an opaque native <see cref="JavaScriptException"/> such as
    /// "Date is not a constructor". Naming them lets the evaluator turn that into an actionable authoring error.
    /// </summary>
    private static readonly string[] StrippedAmbientCapabilities =
        ["Date", "Temporal", "Intl", "Math.random", "crypto", "performance", "process"];

    public ValueTask<JsonElement> EvaluateAsync(ExpressionEvaluationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.CancellationToken.ThrowIfCancellationRequested();

        var definition = request.Definition;
        if (!request.Capabilities.IsBindingPure ||
            !StringComparer.Ordinal.Equals(request.Capabilities.Profile, ExpressionCapabilityProfiles.BindingPureV1))
            throw new InvalidOperationException($"JavaScript binding evaluation requires capability profile '{ExpressionCapabilityProfiles.BindingPureV1}'.");
        if (definition.Options.EnumerateObject().Any())
            throw new InvalidOperationException("The JavaScript binding-pure-v1 evaluator does not support evaluator options.");

        var code = PreparedJavaScript.Binding(definition.Source);

        var engine = IsolatedJintEngine.Create(featureOptions.Value, request.CancellationToken);
        IsolatedJintEngine.SetReadOnlyArgs(engine, request.ParameterValues, featureOptions.Value);
        IsolatedJintEngine.SetReadOnlyVariables(engine, request.AmbientVariables, featureOptions.Value);

        JsValue result;
        try
        {
            result = engine.Evaluate(code.Script);
        }
        catch (Exception failure) when (Diagnose(failure, definition.Source, code, serializing: false, request.CancellationToken) is { } translated)
        {
            throw translated;
        }

        if (result.IsUndefined())
            throw new InvalidOperationException("A JavaScript binding must produce a value. Use an expression or return a value from the statement block; undefined is not supported.");

        // A getter or toJSON in the result runs here, so it can reach for a stripped capability too.
        JsValue serialized;
        try
        {
            serialized = JintResultMaterializer.Serialize(engine, result);
        }
        catch (Exception failure) when (Diagnose(failure, definition.Source, code, serializing: true, request.CancellationToken) is { } translated)
        {
            throw translated;
        }

        return ValueTask.FromResult(JintResultMaterializer.Materialize(serialized, featureOptions.Value));
    }

    /// <summary>
    /// The exception to throw for an engine failure. A raw Jint runtime error (e.g. "Date is not a constructor") is
    /// opaque: it poisons the scheduler work item with no indication of why. When the expression reached for an ambient
    /// capability the deterministic sandbox deliberately withholds, the failure names it; the original error is the inner
    /// exception, and the failure is not swallowed. Any other failure is translated as for every evaluation.
    /// </summary>
    private static Exception? Diagnose(
        Exception failure, string source, PreparedJavaScript.Code code, bool serializing, CancellationToken cancellationToken)
    {
        if (failure is not JavaScriptException exception || ReferencedStrippedCapabilities(source) is not { Length: > 0 } reached)
            return JavaScriptFailures.Translate(failure, code, serializing, cancellationToken);

        var position = JavaScriptFailures.Position(exception, code, serializing);
        return new JavaScriptBindingEvaluationException(
            $"JavaScript binding expression '{source}' referenced ambient capability " +
            $"[{string.Join(", ", reached)}], which is unavailable in the deterministic binding sandbox " +
            $"(profile '{ExpressionCapabilityProfiles.BindingPureV1}'). Time, randomness, locale, and " +
            "environment data must be supplied as workflow inputs or variables instead of read from ambient " +
            $"JavaScript globals. Original evaluator error{(position is { } at ? $" at line {at.Line}, column {at.Column}" : "")}: " +
            exception.Message,
            position?.Line,
            position?.Column,
            exception);
    }

    private static string[] ReferencedStrippedCapabilities(string source) =>
        StrippedAmbientCapabilities
            .Where(capability => IdentifierReference(capability).IsMatch(source))
            .ToArray();

    // Matches the capability as a whole JS member/identifier token (so "Date" matches `new Date()` and
    // `Math.random` matches `Math.random()` but neither matches a substring like "myDate" or "updated").
    private static Regex IdentifierReference(string capability) =>
        new($@"(?<![\w$.]){Regex.Escape(capability)}(?![\w$])", RegexOptions.CultureInvariant);
}
