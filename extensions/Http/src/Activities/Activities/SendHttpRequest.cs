extern alias ActivityContracts;

using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Serialization;
using Elsa.Activities.Http.Connections;
using Elsa.Activities.Http.Constants;
using Elsa.Activities.Http.Options;
using Elsa.Activities.Http.Serialization;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.Options;

namespace Elsa.Activities.Http.Activities;

/// <summary>
/// Sends an outbound HTTP request and captures the response. Ported in spirit from elsa-core's
/// <c>SendHttpRequest</c> and adapted to this repo's transient typed activity model. A pooled
/// <see cref="HttpClient"/> is supplied through constructor-injected infrastructure from
/// <see cref="IHttpClientFactory"/> under the well-known <see cref="HttpActivityConstants.HttpClientName"/>
/// client, so connection pooling, redirect policy and timeouts are configured once by
/// <c>KernelActivitiesHttpFeature</c> rather than per activity.
/// </summary>
/// <remarks>
/// <para>
/// <b>Error model.</b> The activity does not throw for a completed-but-unsuccessful exchange: a received
/// response always returns one complete <see cref="SendHttpRequestResult"/>, and the completion
/// <em>outcome</em> encodes the branch so a workflow can react without faulting.
/// A transport failure emits <see cref="HttpActivityOutcomes.Failed"/> and a timeout emits
/// <see cref="HttpActivityOutcomes.Timeout"/>; only a genuine misconfiguration (a missing URL) or an external
/// cancellation of the workflow faults the activity. A bound http connection that cannot be applied raises
/// the typed connection fault from the composed applicator.
/// </para>
/// <para>
/// <b>Outcome mapping.</b> When <see cref="ExpectedStatusCodes"/> is supplied, each configured code becomes an
/// outcome port named after the numeric status (e.g. <c>"200"</c>, <c>"404"</c>): a matching response branches on
/// that port and a non-matching response branches on <see cref="HttpActivityOutcomes.UnmatchedStatusCode"/>. The
/// per-status ports are derived from the authored value via <see cref="ActivityValueOutcomesAttribute"/> and pinned
/// per node at publish time. When no expected codes are supplied, a 2xx response branches on the default <c>Done</c>
/// outcome and any other status branches on <see cref="HttpActivityOutcomes.Failed"/> (outputs are still captured in
/// every case).
/// </para>
/// <para>
/// <b>Timeout.</b> The optional <see cref="Timeout"/> input, 60 seconds by its declared default as on the kernel (else
/// <c>HttpActivityOptions.DefaultTimeout</c> for a node published without it),
/// is enforced with a linked <see cref="CancellationTokenSource"/> around the send so it composes with the
/// workflow's own cancellation: a timeout cancels only this request, whereas a workflow cancellation
/// propagates as a normal cancellation.
/// </para>
/// <para>
/// <b>Connection.</b> Optional <see cref="Connection"/> is an http service connection. Credentials live on the
/// connection, never on this activity. The composed <see cref="IHttpConnectionApplicator"/> attaches them at
/// send time after <see cref="RequestHeaders"/> so the connection wins over an authored Authorization header.
/// </para>
/// </remarks>
// Static base outcomes. When ExpectedStatusCodes is authored, the compiler adds one outcome per code plus
// "Unmatched status code" (derived from the input via ActivityValueOutcomes) and drops Done: every response then selects
// a code or the unmatched status code (the Done rule, spec 1208 FR-012a). Done is the no-codes success branch.
// ResponseTooLarge is the kernel's: it ends there when the body is larger than the host allows (spec 1256).
[Activity("Elsa.SendHttpRequest", Icon = "Send")]
[ActivityContracts::Elsa.Activities.Background(TimeoutInput = nameof(Timeout), DefaultTimeoutMilliseconds = GuardedDefaultTimeoutMilliseconds, TimeoutOutcome = HttpActivityOutcomes.Timeout)]
[ActivityPalette(Description = "Sends an outbound HTTP request and captures the response.")]
[ActivityOutcome(ActivityOutcomes.Done)]
[ActivityOutcome(HttpActivityOutcomes.Failed)]
[ActivityOutcome(HttpActivityOutcomes.Timeout)]
[ActivityOutcome(HttpActivityOutcomes.ResponseTooLarge)]
[ActivityValueOutcomes(nameof(ExpectedStatusCodes), UnmatchedOutcome = HttpActivityOutcomes.UnmatchedStatusCode)]
public sealed partial class SendHttpRequest(
    IHttpClientFactory httpClientFactory,
    IOptions<HttpActivityOptions> httpActivityOptions,
    IHttpConnectionApplicator connectionApplicator,
    IWorkflowHttpConnectionApplier? guardedConnectionApplier = null,
    IRuntimeSecretMask? guardedSecretMask = null) : Activity<SendHttpRequestResult>
{
    /// <summary>The absolute request URL. Required.</summary>
    [ActivityInput(Key = nameof(Url), Tier = InputTier.Essential)]
    [Required]
    public Uri Url { get; set; } = null!;

    /// <summary>The HTTP method (verb). Defaults to <c>GET</c> when not set.</summary>
    [ActivityInput(Key = nameof(Method), DefaultValue = "GET", DefaultSyntax = "Literal", Options = ["GET", "POST", "PUT", "DELETE", "HEAD"], Tier = InputTier.Essential)]
    public string? Method { get; set; } = "GET";

    /// <summary>Optional request body text, encoded with the declared charset or UTF-8. Empty text sends an empty body; null sends none.</summary>
    [ActivityInput(Key = nameof(Content), Tier = InputTier.Essential)]
    public string? Content { get; set; }

    /// <summary>Media type and optional charset for the request body. Defaults to <c>text/plain</c> with UTF-8.</summary>
    [ActivityInput(Key = nameof(ContentType), DefaultValue = "text/plain", DefaultSyntax = "Literal", Options = ["text/plain", "application/json"], Tier = InputTier.Optional)]
    public string? ContentType { get; set; }

    /// <summary>
    /// Optional request headers to add to the outbound request, keyed by header name. Each value is an array of strings or,
    /// as in Elsa 3, one string; several values of one header are sent as the platform sends them (comma-separated).
    /// </summary>
    [ActivityInput(Key = nameof(RequestHeaders), Tier = InputTier.Optional)]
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
    [ActivityInput(Key = nameof(ExpectedStatusCodes), Tier = InputTier.Optional)]
    public ICollection<int>? ExpectedStatusCodes { get; set; }

    /// <summary>The per-request timeout: 60 seconds, the kernel's default, unless set.</summary>
    [ActivityInput(Key = nameof(Timeout), DefaultValue = "00:01:00", DefaultSyntax = "Literal", Tier = InputTier.Optional)]
    public TimeSpan? Timeout { get; set; }

    protected override async ValueTask<ActivityTransition<SendHttpRequestResult>> ExecuteAsync(ActivityExecutionContext context)
    {
        var url = Url ?? throw new InvalidOperationException("SendHttpRequest requires a non-null Url.");
        var method = Method;
        method = string.IsNullOrWhiteSpace(method) ? "GET" : method.Trim();

        var requestBody = Content;
        MediaTypeHeaderValue? mediaType = null;
        var encoding = Encoding.UTF8;
        if (requestBody is not null)
        {
            if (!MediaTypeHeaderValue.TryParse(string.IsNullOrWhiteSpace(ContentType) ? "text/plain" : ContentType.Trim(), out mediaType))
                return ActivityTransition.Fault<SendHttpRequestResult>(new("http.request.invalid",
                    InvalidRequestMessage(nameof(ContentType), "Use a valid media type.")));
            if (!TryResolveCharset(mediaType, out encoding))
                return ActivityTransition.Fault<SendHttpRequestResult>(new("http.request.invalid",
                    InvalidRequestMessage(nameof(ContentType), "Use a charset this host encodes.")));
        }

        var client = httpClientFactory.CreateClient(HttpActivityConstants.HttpClientName);
        var effectiveTimeout = Timeout is { } t && t > TimeSpan.Zero ? t : httpActivityOptions.Value.DefaultTimeout;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timeoutCts.CancelAfter(effectiveTimeout);

        try
        {
            using var first = await CreateRequestAsync(url, method, requestBody, mediaType, encoding, refreshCredentials: false, context, timeoutCts.Token);
            var canRetry = first.Options.TryGetValue(HttpConnectionApplyOptions.HasRefreshableState, out var refreshable) && refreshable;
            if (canRetry && first.Content is not null)
                await first.Content.LoadIntoBufferAsync(timeoutCts.Token);

            var response = await client.SendAsync(first, HttpCompletionOption.ResponseContentRead, timeoutCts.Token);
            if ((int)response.StatusCode == 401 && canRetry)
            {
                response.Dispose();
                using var retry = await CreateRequestAsync(url, method, requestBody, mediaType, encoding, refreshCredentials: true, context, timeoutCts.Token);
                response = await client.SendAsync(retry, HttpCompletionOption.ResponseContentRead, timeoutCts.Token);
            }

            using (response)
            {
                var body = await response.Content.ReadAsStringAsync(timeoutCts.Token);
                var status = (int)response.StatusCode;

                return ActivityTransition.Complete(
                    new SendHttpRequestResult(status, body, CollectHeaders(response)),
                    DetermineResponseOutcome(status, response.IsSuccessStatusCode));
            }
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            // The workflow itself was cancelled — surface it as a normal cancellation, not a timeout outcome.
            throw;
        }
        catch (OperationCanceledException)
        {
            // Only our linked timeout fired.
            return ActivityTransition.Complete(SendHttpRequestResult.NoResponse, HttpActivityOutcomes.Timeout);
        }
        catch (HttpRequestException)
        {
            return ActivityTransition.Complete(SendHttpRequestResult.NoResponse, HttpActivityOutcomes.Failed);
        }
    }

    private async ValueTask<HttpRequestMessage> CreateRequestAsync(
        Uri url,
        string method,
        string? body,
        MediaTypeHeaderValue? mediaType,
        Encoding encoding,
        bool refreshCredentials,
        ActivityExecutionContext context,
        CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        AddHeaders(request);
        if (body is not null)
        {
            request.Content = new StringContent(body, encoding);
            request.Content.Headers.ContentType = mediaType;
        }
        if (refreshCredentials)
            request.Options.Set(HttpConnectionApplyOptions.RefreshCredentials, true);
        await connectionApplicator.ApplyAsync(request, Connection, context, cancellationToken);
        return request;
    }

    private void AddHeaders(HttpRequestMessage request)
    {
        if (RequestHeaders is null)
            return;

        foreach (var (name, values) in RequestHeaders)
        {
            // A null value is an empty header value, as it was when a header held one string.
            if (values is null)
                request.Headers.TryAddWithoutValidation(name, (string?)null);
            else
                request.Headers.TryAddWithoutValidation(name, values);
        }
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

    private string DetermineResponseOutcome(int status, bool isSuccess)
    {
        // With expected codes authored, branch on the matched code's own outcome port (named after the numeric
        // status) or the catch-all Unmatched-status-code port. These names match the per-node outcomes the compiler
        // pins from ExpectedStatusCodes, so the emitted outcome is always a declared branch (#926).
        if (ExpectedStatusCodes is { Count: > 0 })
            return ExpectedStatusCodes.Contains(status)
                ? status.ToString(CultureInfo.InvariantCulture)
                : HttpActivityOutcomes.UnmatchedStatusCode;

        return isSuccess ? ActivityOutcomes.Done : HttpActivityOutcomes.Failed;
    }

    private static IDictionary<string, string[]> CollectHeaders(HttpResponseMessage response)
    {
        var result = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, values) in response.Headers)
            result[name] = values.ToArray();

        foreach (var (name, values) in response.Content.Headers)
            result[name] = values.ToArray();

        return result;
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
