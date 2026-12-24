extern alias ActivityContracts;

using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Http.Models;
using Elsa.Activities.Http.Serialization;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Microsoft.AspNetCore.Http;

namespace Elsa.Activities.Http.Activities;

/// <summary>Returns one atomic, durable HTTP response instruction.</summary>
/// <remarks>
/// This activity has no live request dependency and does not mutate an ambient workflow-output bag. The runtime
/// commits the returned <see cref="HttpResponseInstruction"/> as the typed activity completion. A synchronous
/// HTTP transport may deliver that committed instruction after its inline workflow drain completes.
/// </remarks>
[RefusesSecretBinding(nameof(Body), SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding(nameof(ContentType), SecretBindingRefusalReason.EchoedToOutput)]
[Activity("Elsa.WriteHttpResponse", Icon = "Reply")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
[Version("1.2.0")]
public sealed partial class WriteHttpResponse : Activity<HttpResponseInstruction>
{
    /// <summary>The HTTP status code to return. Values less than one default to 200.</summary>
    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(StatusCode))]
    [ActivityInput(Key = nameof(StatusCode), DefaultValue = "200", DefaultSyntax = "Literal")]
    public int StatusCode { get; set; } = StatusCodes.Status200OK;

    /// <summary>
    /// The response body to return: any JSON value. Text is sent as is; any other value is sent as JSON text, also when
    /// <see cref="ContentType"/> names a non-JSON type such as <c>application/xml</c>. A literal binds as text and is
    /// never parsed.
    /// </summary>
    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(Body))]
    [ActivityInput(Key = nameof(Body))]
    public JsonElement? Body { get; set; }

    /// <summary>
    /// The response content type (media type) to return. When blank, it is inferred from the body: <c>text/plain</c> for
    /// text, <c>application/json</c> for any other value.
    /// </summary>
    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(ContentType))]
    [ActivityInput(Key = nameof(ContentType))]
    public string? ContentType { get; set; }

    /// <summary>
    /// Response headers to return, keyed by header name. Each value is an array of strings or, as in Elsa 3, one string.
    /// </summary>
    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(Headers))]
    [ActivityInput(Key = nameof(Headers))]
    [JsonConverter(typeof(HttpHeaderValuesJsonConverter))]
    public IDictionary<string, string[]>? Headers { get; set; }

    protected override ValueTask<ActivityTransition<HttpResponseInstruction>> ExecuteAsync(
        ActivityExecutionContext context)
    {
        var instruction = new HttpResponseInstruction(
            StatusCode > 0 ? StatusCode : StatusCodes.Status200OK,
            Headers ?? new Dictionary<string, string[]>(),
            Body,
            ContentType);

        return ValueTask.FromResult(ActivityTransition.Complete(instruction));
    }
}
