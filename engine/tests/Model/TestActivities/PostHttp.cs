using System.Text.Json.Nodes;

namespace Elsa.Workflows.Engine.Model;

/// <summary>
/// A fire-and-forget HTTP send for the tests: an External leaf with one outbound effect, its effect key in the
/// <c>Idempotency-Key</c> header, as <see cref="SendHttpRequest"/> sent it before it became a background job whose response
/// completes the activity (design card 2). The engine's effect-key witnesses (the native simulation, the variant and
/// replay checks, the tenant witnesses) keep exercising an External effect through it.
/// </summary>
[External]
internal sealed class PostHttp : Activity
{
    [Input] public string Url { get; set; } = "";
    [Input] public string Method { get; set; } = "POST";
    [Input] public JsonNode? Body { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(TestContext context)
    {
        var request = new OutboundHttpRequest(Method, Url, Body,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [SendHttpRequest.IdempotencyKeyHeader] = context.EffectKey });
        return new(Complete().With(PrototypeEffects.Send(context, new HttpSendEffect(request))));
    }
}

/// <summary>The tests' builder for <see cref="PostHttp"/>.</summary>
internal static partial class TestWf
{
    public static Node Post(string id, Binding url, Binding? body = null, string method = "POST") =>
        body is null ? Node<PostHttp>(id, ("Url", url), ("Method", method)) : Node<PostHttp>(id, ("Url", url), ("Method", method), ("Body", body));

    public static Node Http(string id, Binding url, Binding? body = null, string method = "POST", Binding? headers = null, int[]? expectedStatusCodes = null,
        TimeSpan? timeout = null, string? connection = null)
    {
        var node = Bind(Job(id, typeof(SendHttpRequest), new NativeBackgroundPlacement(nameof(SendHttpRequest.Timeout), SendHttpRequest.DefaultTimeoutMilliseconds,
            SendHttpRequest.TimeoutOutcome)), [("Url", url), ("Method", method)]);
        if (body is not null) node.Inputs["Body"] = body;
        if (headers is not null) node.Inputs["Headers"] = headers;
        if (expectedStatusCodes is not null) node.Inputs["ExpectedStatusCodes"] = Binding.Literal(expectedStatusCodes);
        if (timeout is { } t) node.Inputs["Timeout"] = Binding.Literal(t.TotalMilliseconds);
        if (connection is not null) node.Inputs["Connection"] = connection;
        return node;
    }

    public static Node Break(string id) => Node<Break>(id);
    public static Node WriteLines(string id, Binding lines) => Node<WriteLines>(id, ("Lines", lines));

    public static Node Fault(string id, Binding? code = null, Binding? message = null, Binding? category = null, Binding? faultType = null)
    {
        var node = Node<Fault>(id);
        if (code is not null) node.Inputs["Code"] = code;
        if (message is not null) node.Inputs["Message"] = message;
        if (category is not null) node.Inputs["Category"] = category;
        if (faultType is not null) node.Inputs["FaultType"] = faultType;
        return node;
    }

    /// <summary>A GraphActivity with its body, its declaration and its inputs bound by name.</summary>
    public static Node WriteLine(string id, Binding text) => Node<WriteLine>(id, ("Text", text));

    public static Node Inline(string id, Binding expression) => Node<Inline>(id, ("Expression", expression));
}
