extern alias ActivityContracts;

using System.Text.Json;
using System.Text.Json.Nodes;
using ActivityContracts::Elsa.Activities;
using Elsa.Activities.Http.Kernel;
using Elsa.Activities.Http.Models;
using Elsa.Http.Core;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Activities.Http.Services;

internal sealed partial class HttpTestRunDriver : ITestRunRequestDriver<EventReply>
{
    public bool HoldsReply(IReadOnlyDictionary<string, string> metadata) =>
        metadata.GetValueOrDefault(HttpEndpointRouting.ResponseModeMetadataKey) == nameof(ResponseMode.Sync);

    public JsonElement EncodeStimulus(JsonElement? stimulus)
    {
        if (stimulus?.Deserialize<HttpRequestModel>(HttpWorkflowRequest.WireOptions) is not { Method.Length: > 0, Path: not null } request)
            throw new ArgumentException("The selected HTTP Test Run is missing its request.");

        var headers = HttpFields.RequestHeaders(Flatten(request.Headers));
        // A form's fields are the request's body, as the live edge reads them.
        var body = request.Form is { } form ? HttpWorkflowRequest.FormBodyOf(form) : ParsedBody(request.Body, headers.GetValueOrDefault("content-type"));
        return JsonSerializer.SerializeToElement(new HttpWorkflowRequest(request.Method, request.Path, body)
        {
            Headers = headers,
            Query = HttpFields.Query(Flatten(request.Query)),
            RouteValues = HttpFields.RouteValues(request.RouteData),
            Files = request.Files,
            FormBody = request.Form is not null
        }, HttpWorkflowRequest.WireOptions);
    }

    public WorkflowTestRunHeldReply CaptureReply(EventReply reply, bool ownerAccepted) =>
        HttpWorkflowResponse.CaptureTestRunReply(HttpWorkflowResponse.Present(reply), ownerAccepted);

    private static JsonNode? ParsedBody(string? body, string? contentType)
    {
        if (string.IsNullOrEmpty(body) || contentType is null) return null;
        var mediaType = contentType.Split(';', 2)[0].Trim();
        if (HttpRequestFields.IsJson(mediaType))
        {
            try { return JsonNode.Parse(body); }
            catch (JsonException) { return null; }
        }
        return mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ? JsonValue.Create(body) : null;
    }

    private static IEnumerable<KeyValuePair<string, string>> Flatten(IReadOnlyDictionary<string, IReadOnlyList<string>> fields) =>
        fields.SelectMany(field => field.Value.Select(value => KeyValuePair.Create(field.Key, value)));
}
