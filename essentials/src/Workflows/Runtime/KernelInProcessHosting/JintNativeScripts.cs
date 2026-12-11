using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>
/// RunJavaScript's engine on the kernel host: the isolated Jint evaluator, with its time, statement and recursion
/// limits. The program sees its arguments as <c>args</c>, a writable local copy (spec 1228). Its result comes back with
/// each number's JSON text kept, and its outcome selection on its own channel: only a returned
/// <c>complete(result, outcomes)</c> selects (spec 1208 FR-007).
/// </summary>
public sealed class JintNativeScripts(IJavaScriptScriptEvaluator evaluator) : INativeScripts
{
    /// <inheritdoc />
    public async ValueTask<NativeScriptResult> EvaluateAsync(string script, JsonObject arguments, bool undefinedAsNull, CancellationToken cancellationToken)
    {
        JavaScriptScriptEvaluationResult result;
        try
        {
            result = await evaluator.EvaluateAsync(new JavaScriptScriptEvaluationRequest(script, JsonSerializer.SerializeToElement(arguments), cancellationToken) { UndefinedAsNull = undefinedAsNull });
        }
        catch (JavaScriptCompletionException invalid)
        {
            throw new NativeScriptCompletionException(invalid.Code, invalid.Message);
        }
        var value = result.Value is { } element ? JsonNode.Parse(element.GetRawText()) : null;
        return result.SelectionState switch
        {
            JavaScriptOutcomeSelectionState.Named => new NativeScriptResult(value, NativeScriptSelection.Named, result.OutcomeNames),
            JavaScriptOutcomeSelectionState.Empty => new NativeScriptResult(value, NativeScriptSelection.Empty),
            _ => new NativeScriptResult(value),
        };
    }
}
