using System.Text.Json.Nodes;

namespace Kernel.Native;

/// <summary>
/// The results of the designer's activities, as the designer runtime serializes them (spec 1257): camelCase member names,
/// null members written unless the designer's type leaves them out. A Native activity completes with one of these when
/// its <c>DesignerResult</c> input is on, which the kernel host's mapper sets on every published node, so a workflow reads
/// the result Studio describes. Without it the activity keeps its Native result, which Native-authored workflows read.
/// </summary>
internal static class DesignerResults
{
    /// <summary>Run JavaScript's <c>RunJavaScriptResult</c>: <c>{ value }</c>, and <c>{}</c> for a null value, which the designer leaves out.</summary>
    public static JsonObject Script(JsonNode? value) => value is null ? [] : new JsonObject { ["value"] = value.DeepClone() };

    /// <summary>Timer's <c>TimerResult</c>.</summary>
    public static JsonObject Timer(string interval) => new() { ["interval"] = interval };

    /// <summary>Cron's <c>CronResult</c>.</summary>
    public static JsonObject Cron(string expression) => new() { ["expression"] = expression };

    /// <summary>Send HTTP Request's <c>SendHttpRequestResult</c>; null members when no response came, as the designer's <c>NoResponse</c>.</summary>
    public static JsonObject Response(int? statusCode, JsonNode? body, JsonObject? headers) => new()
    {
        ["statusCode"] = statusCode,
        ["responseBody"] = body?.DeepClone(),
        ["responseHeaders"] = headers?.DeepClone(),
    };

    /// <summary>A completion with <paramref name="result"/> on <paramref name="outcome"/>.</summary>
    public static Transition Complete(JsonNode? result, string outcome = "Done") => new(TransitionKind.Complete, result, outcome);
}
