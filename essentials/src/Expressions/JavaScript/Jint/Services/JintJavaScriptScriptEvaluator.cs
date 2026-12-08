using System.Text.Json;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Expressions.JavaScript.Core.Exceptions;
using Elsa.Expressions.JavaScript.Jint.Options;
using Jint;
using Microsoft.Extensions.Options;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>
/// Executes transient script-activity programs in the same closed value world as pure bindings. Failures surface as
/// <see cref="JavaScriptEvaluationException"/>, positioned in the program as written.
/// </summary>
internal sealed class JintJavaScriptScriptEvaluator(IOptions<FeatureOptions> featureOptions) : IJavaScriptScriptEvaluator
{
    public ValueTask<JsonElement?> EvaluateAsync(JavaScriptScriptEvaluationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.CancellationToken.ThrowIfCancellationRequested();

        var engine = IsolatedJintEngine.Create(featureOptions.Value, request.CancellationToken);
        IsolatedJintEngine.SetReadOnlyArgs(engine, request.Arguments, featureOptions.Value);

        var code = PreparedJavaScript.Script(request.Source);
        try
        {
            var result = engine.Evaluate(code.Script);
            return ValueTask.FromResult<JsonElement?>(
                result.IsUndefined() ? null : JintResultMaterializer.Materialize(engine, result, featureOptions.Value));
        }
        catch (Exception failure) when (JavaScriptFailures.Translate(failure, code, request.CancellationToken) is { } translated)
        {
            throw translated;
        }
    }
}
