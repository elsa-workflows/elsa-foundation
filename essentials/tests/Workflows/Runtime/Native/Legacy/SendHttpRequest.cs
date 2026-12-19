using Elsa.Primitives.Models;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kernel.Native;

/// <summary>
/// Historical fixture result for <see cref="SendHttpRequest"/>: the status, the headers by lower-case name, and the body. With
/// <see cref="SendHttpRequest.DesignerResult"/> the activity completes with the designer's shape of it instead.
/// </summary>
/// <param name="Headers">
/// Each header's values joined into one text under its lower-case name; with <see cref="SendHttpRequest.DesignerResult"/>,
/// each header's values as an array under the name the server sent.
/// </param>
/// <param name="Body">
/// The body, parsed when its content type says JSON and text otherwise, null when empty; with
/// <see cref="SendHttpRequest.DesignerResult"/>, always the text, empty for an empty body.
/// </param>
public sealed record HttpResponseResult(int StatusCode, JsonObject Headers, JsonNode? Body);

/// <summary>
/// An outbound HTTP request whose response completes the activity (design card 2, option A). It runs as a background job,
/// so the instance still takes a cancel or a timer meanwhile and parallel calls run side by side; the turn commits the
/// job ticket with the evaluated inputs and the effect key, and the job sends the request with the host's client
/// (<see cref="NativeHttpOptions"/>). The effect key goes out as the <c>Idempotency-Key</c> header, unless the author sets
/// that header: the job runs at least once, and a receiver that keeps the keys it has seen drops a repeat.
/// <list type="bullet">
/// <item>Outcomes, as on the old core: one per <see cref="ExpectedStatusCodes"/> entry and <c>Unmatched status code</c>;
/// without expected codes, <c>Done</c> for a 2xx and <c>Failed</c> otherwise. A transport error is <c>Failed</c>, the
/// <see cref="Timeout"/> passing (the HTTP client's or the job's own deadline) is <c>Timeout</c>, and a body over the host's
/// <see cref="NativeHttpOptions.MaxResponseBytes"/> is <c>ResponseTooLarge</c>, with the status and headers and no body.</item>
/// <item>A bad URL or method, a header the rules refuse, or no client faults the activity.</item>
/// <item>Credentials come only through a <see cref="Connection"/> the host resolves when the job runs: the job's
/// arguments are stored, so an authored <c>Authorization</c>, <c>Proxy-Authorization</c>, <c>Cookie</c> or <c>X-Api-Key</c>
/// header is refused, and the result leaves out the <c>Set-Cookie</c> and credential headers a partner sends back.</item>
/// <item>The host's client must not follow redirects or keep cookies (<see cref="NativeHttpOptions"/>): a 3xx is a status
/// like any other, so a Connection's credentials never go to a host the partner names.</item>
/// </list>
/// </summary>
[Background(TimeoutInput = nameof(Timeout), DefaultTimeoutMilliseconds = DefaultTimeoutMilliseconds, TimeoutOutcome = TimeoutOutcome)]
public sealed class SendHttpRequest : Activity<HttpResponseResult?>
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string DoneOutcome = "Done";
    public const string FailedOutcome = "Failed";
    public const string TimeoutOutcome = "Timeout";
    public const string UnmatchedOutcome = "Unmatched status code";
    public const string TooLargeOutcome = "ResponseTooLarge";

    /// <summary>The timeout when <see cref="Timeout"/> is unbound, as the old core's default: 60 seconds.</summary>
    public const long DefaultTimeoutMilliseconds = 60_000;

    /// <summary>The longest <see cref="Timeout"/>: one day.</summary>
    public static readonly TimeSpan MaxTimeout = BoundedTimeout.OneDay;

    private static readonly HashSet<string> Credentials =
        new(["authorization", "proxy-authorization", "cookie", "x-api-key"], StringComparer.OrdinalIgnoreCase);

    // Response headers the result leaves out: what a partner hands back as credentials.
    private static readonly HashSet<string> ReturnedCredentials =
        new(["set-cookie", "set-cookie2", "authorization", "proxy-authorization", "x-api-key"], StringComparer.OrdinalIgnoreCase);

    [Input] public string Url { get; set; } = "";
    [Input] public string Method { get; set; } = "POST";
    /// <summary>The body: a string is sent as its text (text/plain unless <see cref="ContentType"/> says otherwise), any other JSON value as JSON (application/json unless it says otherwise). An empty string sends no content.</summary>
    [Input] public JsonNode? Body { get; set; }
    /// <summary>The body's media type, parameters allowed (<c>text/plain; charset=utf-8</c>).</summary>
    [Input] public string? ContentType { get; set; }
    /// <summary>Request headers: an object of strings, numbers or booleans, without credentials or a content type.</summary>
    [Input] public JsonObject? Headers { get; set; }
    /// <summary>The status codes that each have an outcome of their own: numbers or numeric strings, one or a list.</summary>
    [Input] public JsonNode? ExpectedStatusCodes { get; set; }
    /// <summary>
    /// The HTTP client's timeout and the job's deadline: milliseconds as a number, or a time span (<c>00:00:30</c>,
    /// <c>PT30S</c>); at most <see cref="MaxTimeout"/>, 60 seconds when unbound.
    /// </summary>
    [Input] public JsonNode? Timeout { get; set; }
    /// <summary>The name of the Connection whose credentials the host adds when the job runs.</summary>
    [Input] public string? Connection { get; set; }

    /// <summary>
    /// Whether the result has the shape the designer's activity returns (spec 1250, spec 1257):
    /// <c>{ statusCode, responseBody, responseHeaders }</c>, the body as text, never parsed, and each header's values as an
    /// array under the name the server sent; without a response, each member is null. A charset the host does not know
    /// then faults the activity. The mapper sets it for every published node.
    /// </summary>
    [Input] public bool DesignerResult { get; set; }

    protected override async ValueTask<Transition> ExecuteAsync(ActivityContext context)
    {
        if (context.PrototypeBackgroundServices is not NativeHttpOptions { Client: { } client } fixtureHttpOptions) return Fault("http.sender.unavailable", "The host composes no HTTP client for SendHttpRequest.");
        if (!BoundedTimeout.TryParse(Timeout, MaxTimeout, out var timeout))
            return Fault("http.request.invalid", $"The timeout '{Timeout?.ToJsonString()}' is not milliseconds or a time span of at most a day.");
        if (!TryStatusCodes(ExpectedStatusCodes, out var expected))
            return Fault("http.request.invalid", $"The expected status codes '{ExpectedStatusCodes?.ToJsonString()}' are not status codes.");
        using var request = Request(context, out var refused);
        if (request is null) return Fault("http.request.invalid", refused!);
        var usesScopedConnection = Connection is { Length: > 0 } && fixtureHttpOptions.ApplyConnection is not null;
        if (Connection is { Length: > 0 } connection && !usesScopedConnection)
        {
            if (fixtureHttpOptions.Connection is not { } resolve) return Fault("http.connection.unavailable", $"The host resolves no Connection, so '{connection}' cannot be used.");
            foreach (var (name, value) in await resolve(connection, context.CancellationToken))
                if (!request.Headers.TryAddWithoutValidation(name, value)) request.Content?.Headers.TryAddWithoutValidation(name, value);
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        deadline.CancelAfter(timeout ?? TimeSpan.FromMilliseconds(DefaultTimeoutMilliseconds));
        try
        {
            using var mask = await ApplyConnectionAsync(request, context, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            var sent = request.RequestUri;     // a client that follows a redirect rewrites the request it sends
            // Headers first, so that the body is read only as far as the cap: an HttpClient would buffer all of it.
            using var response = client is HttpClient http
                ? await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                : await client.SendAsync(request, deadline.Token);
            // The response answers the URI sent, unless the client followed a redirect, which carried this request's headers
            // to the URI it landed on. This only reports the leak; NativeHttpOptions.CreateClient's client prevents it.
            if (response.RequestMessage?.RequestUri is { } answered && answered != sent)
                return Fault("http.client.redirects", mask is null
                    ? $"The host's HTTP client followed a redirect to {answered.GetLeftPart(UriPartial.Authority)}; it must not (NativeHttpOptions.CreateClient)."
                    : "The bound HTTP client followed a redirect. Use a client that keeps redirects disabled.");
            var headers = ResponseHeaders(response, mask, DesignerResult);
            var status = (int)response.StatusCode;
            var (body, tooLarge, unknownCharset) = await ReadAsync(response, fixtureHttpOptions.MaxResponseBytes, mask is not null, DesignerResult, deadline.Token);
            if (unknownCharset is not null)
                return Fault("http.response.invalid", $"The response names the charset '{unknownCharset}', which this host cannot read.");
            return tooLarge
                ? Completed(new HttpResponseResult(status, headers, null), TooLargeOutcome)
                : Completed(new HttpResponseResult(status, headers, mask is null ? body : MaskBody(body, mask)), OutcomeOf(status, expected));
        }
        catch (BoundConnectionUnavailableException)
        {
            return Fault("http.connection.unavailable", "The job could not apply its bound HTTP Connection.");
        }
        catch (OperationCanceledException) when (!context.CancellationToken.IsCancellationRequested)
        {
            return Completed(null, TimeoutOutcome);
        }
        catch (Exception transport) when (transport is HttpRequestException or IOException or InvalidDataException && !context.CancellationToken.IsCancellationRequested)
        {
            return Completed(null, FailedOutcome);     // a refused connection, a reset mid-body, a broken encoding
        }
        catch (Exception) when (usesScopedConnection)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            return Fault("http.connection.response.invalid", "The job could not read a safe bound HTTP response.");
        }
    }

    // With DesignerResult, the designer's SendHttpRequestResult (spec 1257): no response is null members, as its NoResponse.
    private Transition Completed(HttpResponseResult? result, string outcome) => DesignerResult
        ? DesignerResults.Complete(DesignerHttpResults.OutboundResponse(result?.StatusCode, result?.Body, result?.Headers), outcome)
        : Complete(result, outcome);

    private async ValueTask<INativeHttpConnectionMask?> ApplyConnectionAsync(HttpRequestMessage request, ActivityContext context,
        CancellationToken cancellationToken)
    {
        if (Connection is not { Length: > 0 } name || context.PrototypeBackgroundServices is not NativeHttpOptions { ApplyConnection: { } apply })
            return null;

        var selectedKey = request.Headers.NonValidated[IdempotencyKeyHeader].ToArray();
        INativeHttpConnectionMask? mask;
        try
        {
            mask = await apply(request, name, context.JobTenant, context.EffectKey, cancellationToken);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // The resolver can hold credential values even when it fails. Never expose its exception to the job.
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception)
        {
            throw new BoundConnectionUnavailableException();
        }

        if (mask is null)
            throw new BoundConnectionUnavailableException();
        if (!request.Headers.NonValidated.TryGetValues(IdempotencyKeyHeader, out var appliedKey) ||
            !selectedKey.SequenceEqual(appliedKey, StringComparer.Ordinal))
        {
            mask.Dispose();
            throw new BoundConnectionUnavailableException();
        }
        return mask;
    }

    private sealed class BoundConnectionUnavailableException : Exception;

    private static bool TryStatusCodes(JsonNode? value, out int[] codes)
    {
        codes = [];
        var list = value switch { null => [], JsonArray array => array.ToArray(), _ => [value] };
        var parsed = new List<int>(list.Length);
        foreach (var item in list)
        {
            if (item is not JsonValue scalar) return false;
            var text = scalar.GetValueKind() switch
            {
                JsonValueKind.Number => scalar.ToJsonString(),
                JsonValueKind.String => scalar.TryGetValue<string>(out var s) ? s : null,
                _ => null,
            };
            if (text is not null && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                if (number is < 100 or > 599) return false;
                parsed.Add(number);
            }
            else return false;
        }
        codes = [.. parsed];
        return true;
    }

    private static string OutcomeOf(int status, int[] expected) => expected.Length > 0
        ? expected.Contains(status) ? status.ToString(CultureInfo.InvariantCulture) : UnmatchedOutcome
        : status is >= 200 and < 300 ? DoneOutcome : FailedOutcome;

    private HttpRequestMessage? Request(ActivityContext context, out string? refused)
    {
        refused = null;
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
        {
            refused = $"'{Url}' is not an absolute http or https URL.";
            return null;
        }
        HttpRequestMessage request;
        try { request = new HttpRequestMessage(new HttpMethod(Method), url); }
        catch (FormatException) { refused = $"'{Method}' is not an HTTP method."; return null; }
        MediaTypeHeaderValue? mediaType = null;
        if (ContentType is { } type && !MediaTypeHeaderValue.TryParse(type, out mediaType))
        {
            refused = $"'{type}' is not a media type.";
            request.Dispose();
            return null;
        }
        // An empty string sends no content, as the old core's empty Content does.
        if (Body is not null && !(Body is JsonValue empty && empty.TryGetValue<string>(out var none) && none.Length == 0))
        {
            // A string is sent as its text, whatever the media type says; any other value as JSON. Without a content type a
            // string goes as text/plain and anything else as application/json.
            var text = Body is JsonValue value && value.TryGetValue<string>(out var plain) ? plain : null;
            mediaType ??= new MediaTypeHeaderValue(text is null ? "application/json" : "text/plain");
            var encoding = Encoding.UTF8;
            if (mediaType.CharSet is { Length: > 0 } charset)
                try { encoding = Encoding.GetEncoding(charset.Trim('"')); }
                catch (Exception unknown) when (unknown is ArgumentException or NotSupportedException) { refused = $"'{charset}' is not a charset this host encodes."; request.Dispose(); return null; }
            else mediaType.CharSet = "utf-8";
            request.Content = new StringContent(text ?? Body.ToJsonString(), encoding);
            request.Content.Headers.ContentType = mediaType;
        }
        var keyed = false;
        foreach (var (name, value) in Headers ?? [])
        {
            if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                refused = "The body's media type is the ContentType input, not a header.";
                request.Dispose();
                return null;
            }
            if (Credentials.Contains(name))
            {
                refused = $"The header '{name}' carries credentials; they come through a Connection, which the host resolves when the job runs.";
                request.Dispose();
                return null;
            }
            var header = value is JsonValue scalar ? scalar.GetValueKind() switch
            {
                JsonValueKind.String => scalar.TryGetValue<string>(out var str) ? str : JsonSerializer.Deserialize<string>(scalar.ToJsonString()),
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => scalar.ToJsonString(),
                _ => null,
            } : null;
            if (header is null || header.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0 ||
                !request.Headers.TryAddWithoutValidation(name, header) && request.Content?.Headers.TryAddWithoutValidation(name, header) != true)
            {
                refused = $"The header '{name}' is not a valid request header with a string, number or boolean value.";
                request.Dispose();
                return null;
            }
            keyed |= string.Equals(name, IdempotencyKeyHeader, StringComparison.OrdinalIgnoreCase);
        }
        if (!keyed) request.Headers.TryAddWithoutValidation(IdempotencyKeyHeader, context.EffectKey);
        return request;
    }

    private static JsonObject ResponseHeaders(HttpResponseMessage response, INativeHttpConnectionMask? mask, bool designer)
    {
        var headers = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
        {
            var key = name.ToLowerInvariant();
            if (ReturnedCredentials.Contains(name) || mask is not null && (mask.Mask(name) != name || mask.Mask(key) != key))
                continue;

            if (!headers.TryGetValue(designer ? name : key, out var held)) headers[designer ? name : key] = held = [];
            if (designer) held.AddRange(values.Select(value => mask?.Mask(value) ?? value));
            else
            {
                var joined = string.Join(", ", values);
                held.Add(mask?.Mask(joined) ?? joined);
            }
        }
        var result = new JsonObject();
        foreach (var (name, values) in headers)
            result[name] = designer
                ? new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray())
                : JsonValue.Create(string.Join(", ", values));
        return result;
    }

    private static JsonNode? MaskBody(JsonNode? body, INativeHttpConnectionMask mask)
    {
        switch (body)
        {
            case JsonObject obj:
                var masked = new JsonObject();
                foreach (var (name, value) in obj)
                    if (mask.Mask(name) == name)
                        masked.Add(name, MaskBody(value, mask));
                return masked;
            case JsonArray array:
                return new JsonArray(array.Select(item => MaskBody(item, mask)).ToArray());
            case JsonValue scalar when scalar.TryGetValue<string>(out var text):
                return JsonValue.Create(mask.Mask(text));
            case JsonValue scalar:
                var raw = scalar.ToJsonString();
                var safe = mask.Mask(raw);
                return safe == raw ? scalar.DeepClone() : JsonValue.Create(safe);
            default:
                return null;
        }
    }

    // Longest mark first: the UTF-32 mark starts with the UTF-16 one.
    private static readonly Encoding[] MarkedEncodings = [Encoding.UTF8, Encoding.UTF32, Encoding.Unicode, Encoding.BigEndianUnicode];

    // The body up to the host's cap: past it, nothing is kept. JSON is parsed when the content type says so; else text.
    // With the designer's shape the body is its text, whatever the content type, and a charset the host lacks is reported.
    private static async Task<(JsonNode? Body, bool TooLarge, string? UnknownCharset)> ReadAsync(HttpResponseMessage response, int maxBytes,
        bool strictJson, bool designer, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is { } length && length > maxBytes) return (null, true, null);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new MemoryStream();
        var chunk = new byte[8_192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes) return (null, true, null);
            buffer.Write(chunk, 0, read);
        }
        // The designer's activity reads an empty body as empty text before it looks at the charset.
        if (designer && buffer.Length == 0) return (JsonValue.Create(""), false, null);
        var encoding = Encoding.UTF8;
        var declared = false;
        if (response.Content.Headers.ContentType?.CharSet is { Length: > 0 } charset)
            try { encoding = Encoding.GetEncoding(charset.Trim('"')); declared = true; }
            catch (Exception unknown) when (unknown is ArgumentException or NotSupportedException)
            {
                // Without the designer's shape, a charset this host lacks reads as UTF-8.
                if (designer) return (null, false, charset);
            }
        if (buffer.Length == 0) return (null, false, null);
        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        if (designer)
        {
            // As the designer's activity reads it: a named charset decodes the body, and only its own byte order mark
            // is left out of the text; without one a byte order mark names the encoding.
            if (!declared)
                foreach (var marked in MarkedEncodings)
                    if (bytes.StartsWith(marked.Preamble)) { encoding = marked; break; }
            if (bytes.StartsWith(encoding.Preamble)) bytes = bytes[encoding.Preamble.Length..];
        }
        var text = encoding.GetString(bytes);
        if (!designer && response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
            try { return (JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = !strictJson }), false, null); }
            catch (JsonException) { }
        return (JsonValue.Create(text), false, null);
    }
}
