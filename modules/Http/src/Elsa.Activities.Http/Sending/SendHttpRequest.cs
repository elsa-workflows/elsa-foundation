using System.Globalization;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json.Serialization;
using Elsa.Activities.Http.Headers;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

using Elsa.Activities.Composition;

namespace Elsa.Activities.Http.Sending;

/// <summary>Sends an outbound HTTP request in a background job and returns the response.</summary>
/// <remarks>
/// <para>
/// <b>Error model.</b> A received response always completes the activity with one <see cref="SendHttpRequestResult"/>, and
/// the <em>outcome</em> encodes the branch, so a workflow can react without faulting. A transport failure completes with
/// <see cref="HttpActivityOutcomes.Failed"/>, a timeout with <see cref="HttpActivityOutcomes.Timeout"/> and a body over
/// 256 KiB with <see cref="HttpActivityOutcomes.ResponseTooLarge"/>. An invalid input faults with
/// <c>http.request.invalid</c> before anything is sent. With <see cref="FailWhenRequestFails"/> on, a transport failure, a
/// timeout and a status that would select <see cref="HttpActivityOutcomes.Failed"/> or
/// <see cref="HttpActivityOutcomes.UnmatchedStatusCode"/> fault too, without a result, so that the incident strategy of the
/// workflow applies.
/// </para>
/// <para>
/// <b>Outcomes.</b> Without <see cref="ExpectedStatusCodes"/>, a 2xx response selects <c>Done</c> and any other
/// <see cref="HttpActivityOutcomes.Failed"/>. With them, each code is an outcome named after it (<c>"200"</c>,
/// <c>"404"</c>), pinned per node when the workflow is published, and any other response selects
/// <see cref="HttpActivityOutcomes.UnmatchedStatusCode"/>; <c>Done</c> is then no outcome of the node.
/// </para>
/// <para>
/// <b>Credentials.</b> They live on the bound <see cref="Connection"/>, never on this activity: the host resolves the
/// connection when the job runs, applies it after <see cref="RequestHeaders"/> and masks its secrets in the result.
/// Redirects are not followed, so a credential reaches only the address the connection admits.
/// </para>
/// <para>
/// <b>Retries.</b> Every attempt of the job sends the same <c>Idempotency-Key</c>, unless the author sets one.
/// </para>
/// </remarks>
[Activity("Elsa.SendHttpRequest", Icon = "Send")]
[Characteristic<MayHaveExternalEffects>(true, "Sends a request to an external service.")]
[Characteristic<MayStartWorkflow>(false, "Does not directly request a child workflow.")]
[Background(TimeoutInput = nameof(Timeout), DefaultTimeoutMilliseconds = DefaultTimeoutMilliseconds, TimeoutOutcome = HttpActivityOutcomes.Timeout,
    TimeoutFaultInput = nameof(FailWhenRequestFails))]
[ActivityPalette(Description = "Sends an outbound HTTP request and captures the response.")]
[ActivityOutcome("Done")]
[ActivityOutcome(HttpActivityOutcomes.Failed)]
[ActivityOutcome(HttpActivityOutcomes.Timeout)]
[ActivityOutcome(HttpActivityOutcomes.ResponseTooLarge)]
[ActivityValueOutcomes(nameof(ExpectedStatusCodes), UnmatchedOutcome = HttpActivityOutcomes.UnmatchedStatusCode, SelectsOnEveryCompletion = true)]
public sealed class SendHttpRequest(
    IHttpClientFactory httpClientFactory,
    WorkflowConnectionAdmission? connectionAdmission = null,
    IWorkflowExecutionPartitionAccessor? partition = null,
    IWorkflowHttpConnectionApplier? connectionApplier = null,
    IRuntimeSecretMask? secretMask = null) : Activity<SendHttpRequestResult>
{
    internal const string ClientName = "Elsa.Activities.Http.Send";
    private const int DefaultTimeoutMilliseconds = 60_000;
    private const int MaxResponseBytes = 256 * 1_024;
    private const string IdempotencyKeyHeader = "Idempotency-Key";
    // The definition is refused when it sets one of these. The run refuses them too, for a header map made while it runs.
    private static readonly HashSet<string> CredentialHeaders =
        new(typeof(SendHttpRequest).GetProperty(nameof(RequestHeaders))!.GetCustomAttribute<ActivityInputAttribute>()!.CredentialKeys!, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ReturnedCredentials =
        new(["set-cookie", "set-cookie2", "authorization", "proxy-authorization", "x-api-key"], StringComparer.OrdinalIgnoreCase);
    private static readonly Encoding[] MarkedEncodings = [Encoding.UTF8, Encoding.UTF32, Encoding.Unicode, Encoding.BigEndianUnicode];

    /// <summary>The absolute request URL. Required.</summary>
    [ActivityInput(Key = nameof(Url), Tier = InputTier.Essential)]
    [Required]
    [JsonConverter(typeof(HttpAddressJsonConverter))]
    public Uri Url { get; set; } = null!;

    /// <summary>The HTTP method (verb). Defaults to <c>GET</c> when blank or not set.</summary>
    [ActivityInput(Key = nameof(Method), DefaultValue = "GET", DefaultSyntax = "Literal", Options = ["GET", "POST", "PUT", "DELETE", "HEAD"], Tier = InputTier.Essential)]
    public string? Method { get; set; } = "GET";

    /// <summary>
    /// Optional request body text, encoded with the declared charset or UTF-8. A value that is not text is sent as its
    /// JSON text. Empty text sends an empty body; null sends none.
    /// </summary>
    [ActivityInput(Key = nameof(Content), Tier = InputTier.Essential, UIHint = ActivityInputUIHints.MultiLine)]
    [JsonConverter(typeof(HttpBodyTextJsonConverter))]
    public string? Content { get; set; }

    /// <summary>Media type and optional charset for the request body. Defaults to <c>text/plain</c> with UTF-8.</summary>
    [ActivityInput(
        Key = nameof(ContentType),
        UIHint = ActivityInputUIHints.ComboBox,
        Options = ["text/plain", "application/json", "application/x-www-form-urlencoded", "application/xml"],
        DefaultValue = "text/plain",
        DefaultSyntax = "Literal",
        Tier = InputTier.Optional)]
    public string? ContentType { get; set; }

    /// <summary>
    /// Optional request headers to add to the outbound request, keyed by header name. Each value is an array of strings or,
    /// as in Elsa 3, one string; several values of one header are sent as the platform sends them (comma-separated). A
    /// credential header is refused: bind <see cref="Connection"/>.
    /// </summary>
    [ActivityInput(Key = nameof(RequestHeaders), Tier = InputTier.Optional, CredentialKeys = ["Authorization", "Proxy-Authorization", "Cookie", "X-Api-Key"])]
    [JsonConverter(typeof(HttpHeaderValuesJsonConverter))]
    public IDictionary<string, string[]>? RequestHeaders { get; set; }

    /// <summary>
    /// Optional http service connection. The binding holds a <see cref="ConnectionReference"/> (name and type
    /// only). Credentials resolve through the connection at send time and never enter workflow state.
    /// </summary>
    [ActivityInput(Key = nameof(Connection), DisplayName = "Connection", Tier = InputTier.Essential)]
    [ActivityConnection(ConnectionType = "http")]
    public ConnectionReference? Connection { get; set; }

    /// <summary>Optional set of status codes that should branch on the matching numeric outcome; others branch on <c>Unmatched</c>.</summary>
    [ActivityInput(Key = nameof(ExpectedStatusCodes), UIHint = ActivityInputUIHints.ComboBox, Tier = InputTier.Optional)]
    [ActivityInputOption("200 OK", 200)]
    [ActivityInputOption("201 Created", 201)]
    [ActivityInputOption("202 Accepted", 202)]
    [ActivityInputOption("204 No Content", 204)]
    [ActivityInputOption("301 Moved Permanently", 301)]
    [ActivityInputOption("302 Found", 302)]
    [ActivityInputOption("304 Not Modified", 304)]
    [ActivityInputOption("400 Bad Request", 400)]
    [ActivityInputOption("401 Unauthorized", 401)]
    [ActivityInputOption("403 Forbidden", 403)]
    [ActivityInputOption("404 Not Found", 404)]
    [ActivityInputOption("409 Conflict", 409)]
    [ActivityInputOption("422 Unprocessable Content", 422)]
    [ActivityInputOption("429 Too Many Requests", 429)]
    [ActivityInputOption("500 Internal Server Error", 500)]
    [ActivityInputOption("502 Bad Gateway", 502)]
    [ActivityInputOption("503 Service Unavailable", 503)]
    [ActivityInputOption("504 Gateway Timeout", 504)]
    [JsonConverter(typeof(HttpStatusCodesJsonConverter))]
    public ICollection<int>? ExpectedStatusCodes { get; set; }

    /// <summary>The per-request timeout as a time span or milliseconds, at most a day: 60 seconds unless set.</summary>
    [ActivityInput(Key = nameof(Timeout), DefaultValue = "00:01:00", DefaultSyntax = "Literal", Tier = InputTier.Optional)]
    [JsonConverter(typeof(HttpTimeoutJsonConverter))]
    public TimeSpan? Timeout { get; set; }

    /// <summary>
    /// Whether the activity fails, instead of selecting an outcome, when the connection failed, no answer came in time or the status
    /// is not one that the workflow expects. The workflow's incident strategy then decides what happens, such as waiting for a retry.
    /// </summary>
    [ActivityInput(Key = nameof(FailWhenRequestFails), DisplayName = "Fail when the request fails",
        Description = "Fail instead of choosing an outcome when there is no answer, or a status that is not expected (by default, not 2xx). The response is not kept. The workflow's incident strategy then applies.",
        DefaultValue = "false", DefaultSyntax = "Literal", Tier = InputTier.Optional)]
    public bool FailWhenRequestFails { get; set; }

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        using var request = new HttpRequestMessage();
        if (ConfigureRequest(request, context.EffectKey) is { } invalid)
            return Fault(HttpInputException.Code, HttpInputException.Describe(invalid.Input, invalid.Message));

        var mask = Connection is null ? null : secretMask;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        deadline.CancelAfter(Timeout ?? TimeSpan.FromMilliseconds(DefaultTimeoutMilliseconds));
        try
        {
            if (Connection is not null && !await ApplyConnectionAsync(request, Connection, mask, context.EffectKey, deadline.Token))
                return Fault("http.connection.unavailable", "The job could not apply its bound HTTP Connection.");

            deadline.Token.ThrowIfCancellationRequested();
            using var client = httpClientFactory.CreateClient(ClientName);
            var sent = request.RequestUri;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.RequestMessage?.RequestUri is { } answered && answered != sent)
                return Fault("http.client.redirects", "The HTTP client followed a redirect. Use a client that keeps redirects disabled.");

            var status = (int)response.StatusCode;
            var outcome = ResponseOutcome(status, response.IsSuccessStatusCode);
            if (FailWhenRequestFails && outcome is (HttpActivityOutcomes.Failed or HttpActivityOutcomes.UnmatchedStatusCode))
                return RequestFailed($"The server answered with status {status}.");

            var headers = ResponseHeaders(response, mask, context.EffectKey);
            var (body, oversized, charset) = await ReadBodyAsync(response, deadline.Token);
            if (charset is not null)
                return Fault("http.response.invalid", mask is null
                    ? $"The response names the charset '{charset}', which this host cannot read."
                    : "The response names a charset this host cannot read.");
            if (oversized)
                return Complete(new(status, null, headers), HttpActivityOutcomes.ResponseTooLarge);

            return Complete(new(status, mask?.Mask(context.EffectKey, body!) ?? body, headers), outcome);
        }
        catch (OperationCanceledException) when (!context.CancellationToken.IsCancellationRequested)
        {
            return FailWhenRequestFails
                ? RequestFailed("No answer came within the time limit.")
                : Complete(SendHttpRequestResult.NoResponse, HttpActivityOutcomes.Timeout);
        }
        catch (Exception transport) when (transport is HttpRequestException or IOException or InvalidDataException && !context.CancellationToken.IsCancellationRequested)
        {
            return FailWhenRequestFails
                ? RequestFailed("The connection failed before an answer was read.")
                : Complete(SendHttpRequestResult.NoResponse, HttpActivityOutcomes.Failed);
        }
        catch (Exception) when (mask is not null)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            return Fault("http.connection.response.invalid", "The job could not read a safe bound HTTP response.");
        }
        finally
        {
            mask?.Release(context.EffectKey);
        }
    }

    private static ActivityTransition RequestFailed(string message) => Fault("http.request.failed", message);

    private string ResponseOutcome(int status, bool succeeded)
    {
        if (ExpectedStatusCodes is not { Count: > 0 } expected) return succeeded ? "Done" : HttpActivityOutcomes.Failed;
        return expected.Contains(status) ? status.ToString(CultureInfo.InvariantCulture) : HttpActivityOutcomes.UnmatchedStatusCode;
    }

    private (string Input, string Message)? ConfigureRequest(HttpRequestMessage request, string effectKey)
    {
        request.RequestUri = Url;
        try { request.Method = string.IsNullOrWhiteSpace(Method) ? HttpMethod.Get : new HttpMethod(Method.Trim()); }
        catch (FormatException) { return (nameof(Method), "Use a valid HTTP method."); }

        if (Content is not null)
        {
            if (!MediaTypeHeaderValue.TryParse(string.IsNullOrWhiteSpace(ContentType) ? "text/plain" : ContentType.Trim(), out var mediaType))
                return (nameof(ContentType), "Use a valid media type.");
            if (!TryResolveCharset(mediaType, out var encoding))
                return (nameof(ContentType), "Use a charset this host encodes.");
            request.Content = new StringContent(Content, encoding);
            request.Content.Headers.ContentType = mediaType;
        }

        foreach (var (name, values) in RequestHeaders ?? new Dictionary<string, string[]>())
        {
            if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
                return (nameof(RequestHeaders), "The body's media type is the ContentType input, not a header.");
            if (CredentialHeaders.Contains(name))
                return (nameof(RequestHeaders), "A credential header must be supplied by a Connection, which the host resolves when the job runs.");

            // A null value is an empty header value.
            var sent = values ?? [""];
            if (sent.Any(value => value is null || value.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0) ||
                !request.Headers.TryAddWithoutValidation(name, sent) && request.Content?.Headers.TryAddWithoutValidation(name, sent) != true)
                return (nameof(RequestHeaders), "Use valid request headers with text values.");
        }

        if (!request.Headers.Contains(IdempotencyKeyHeader))
            request.Headers.TryAddWithoutValidation(IdempotencyKeyHeader, effectKey);
        return null;
    }

    private static bool TryResolveCharset(MediaTypeHeaderValue mediaType, out Encoding encoding)
    {
        encoding = Encoding.UTF8;
        if (mediaType.CharSet is not { Length: > 0 } charset)
        {
            mediaType.CharSet = encoding.WebName;
            return true;
        }

        try
        {
            encoding = Encoding.GetEncoding(charset.Trim('"'));
            return true;
        }
        catch (Exception unknown) when (unknown is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private async ValueTask<bool> ApplyConnectionAsync(HttpRequestMessage request, ConnectionReference connection,
        IRuntimeSecretMask? mask, string executionId, CancellationToken cancellationToken)
    {
        if (mask is null || connectionApplier is null || connectionAdmission is not { Applies: true } ||
            partition?.Current.Value is not { } tenant || string.IsNullOrWhiteSpace(connection.Name))
            return false;

        var key = request.Headers.NonValidated[IdempotencyKeyHeader].ToArray();
        try { await connectionApplier.ApplyAsync(request, connection.Name, tenant, mask, executionId, cancellationToken); }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception) { return false; }
        return request.Headers.NonValidated.TryGetValues(IdempotencyKeyHeader, out var applied) &&
            key.SequenceEqual(applied, StringComparer.Ordinal);
    }

    private static IDictionary<string, string[]> ResponseHeaders(HttpResponseMessage response, IRuntimeSecretMask? mask, string invocation)
    {
        var headerValues = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
        {
            var lower = name.ToLowerInvariant();
            if (ReturnedCredentials.Contains(name) ||
                mask is not null && (mask.Mask(invocation, name) != name || mask.Mask(invocation, lower) != lower))
                continue;

            if (!headerValues.TryGetValue(name, out var held)) headerValues[name] = held = [];
            held.AddRange(values.Select(value => mask?.Mask(invocation, value) ?? value));
        }

        return headerValues.ToDictionary(header => header.Key, header => header.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<(string? Body, bool Oversized, string? UnknownCharset)> ReadBodyAsync(HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is > MaxResponseBytes) return (null, true, null);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[8_192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes) return (null, true, null);
            buffer.Write(chunk, 0, read);
        }

        if (buffer.Length == 0) return ("", false, null);
        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        var encoding = Encoding.UTF8;
        if (response.Content.Headers.ContentType?.CharSet is { Length: > 0 } charset)
        {
            try { encoding = Encoding.GetEncoding(charset.Trim('"')); }
            catch (Exception unknown) when (unknown is ArgumentException or NotSupportedException)
            {
                return (null, false, charset);
            }
        }
        else
        {
            foreach (var marked in MarkedEncodings)
                if (bytes.StartsWith(marked.Preamble))
                {
                    encoding = marked;
                    break;
                }
        }

        if (bytes.StartsWith(encoding.Preamble)) bytes = bytes[encoding.Preamble.Length..];
        return (encoding.GetString(bytes), false, null);
    }
}

/// <summary>The atomic response document returned by <see cref="SendHttpRequest"/>.</summary>
public sealed record SendHttpRequestResult(
    [property: Output(Key = "StatusCode", Path = "statusCode")] int? StatusCode,
    [property: Output(
        Key = "ResponseBody",
        Path = "responseBody",
        HasSourceRepresentation = true,
        SourceRepresentation = ValueRepresentation.FormattedContent)]
    string? ResponseBody,
    [property: Output(Key = "ResponseHeaders", Path = "responseHeaders")] IDictionary<string, string[]>? ResponseHeaders)
{
    public static SendHttpRequestResult NoResponse { get; } = new(null, null, null);
}
