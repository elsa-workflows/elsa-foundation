using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Http.Headers;

namespace Elsa.Activities.Http.Responding;

/// <summary>Returns one atomic, durable HTTP response instruction.</summary>
/// <remarks>
/// This activity has no live request dependency. The runtime commits the returned <see cref="HttpResponseInstruction"/>
/// as the activity's result, and a caller that waits for the run gets that committed instruction as its reply.
/// </remarks>
[RefusesSecretBinding(nameof(Body), SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding(nameof(ContentType), SecretBindingRefusalReason.EchoedToOutput)]
[Activity("Elsa.WriteHttpResponse", Icon = "Reply")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
[Version("1.2.0")]
public sealed class WriteHttpResponse : Activity<HttpResponseInstruction>
{
    /// <summary>The HTTP status code to return. Values less than one default to 200.</summary>
    [ActivityInput(Key = nameof(StatusCode), DefaultValue = "200", DefaultSyntax = "Literal")]
    public int StatusCode { get; set; } = 200;

    /// <summary>
    /// The response body to return: any JSON value. Text is sent as is; any other value is sent as JSON text, also when
    /// <see cref="ContentType"/> names a non-JSON type such as <c>application/xml</c>. A literal binds as text and is
    /// never parsed.
    /// </summary>
    [ActivityInput(Key = nameof(Body))]
    public JsonElement? Body { get; set; }

    /// <summary>
    /// The response content type (media type) to return. When blank, it is inferred from the body: <c>text/plain</c> for
    /// text, <c>application/json</c> for any other value.
    /// </summary>
    [ActivityInput(
        Key = nameof(ContentType),
        UIHint = ActivityInputUIHints.ComboBox,
        Options = ["application/json", "application/problem+json", "text/plain", "text/html", "text/csv", "application/xml"])]
    public string? ContentType { get; set; }

    /// <summary>
    /// Response headers to return, keyed by header name. Each value is an array of strings or, as in Elsa 3, one string.
    /// </summary>
    [ActivityInput(Key = nameof(Headers))]
    [JsonConverter(typeof(HttpHeaderValuesJsonConverter))]
    public IDictionary<string, string[]>? Headers { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        try
        {
            var headers = Headers ?? new Dictionary<string, string[]>();
            HttpFields.CheckResponseHeaders(headers);
            var completed = Complete(new HttpResponseInstruction(StatusCode > 0 ? StatusCode : 200, headers, Body, ContentType));
            return ValueTask.FromResult(completed.With(Effect.Reply(completed.Result)));
        }
        catch (HttpFieldsException refused)
        {
            return ValueTask.FromResult(Fault("http.headers.invalid", refused.Message));
        }
    }
}
