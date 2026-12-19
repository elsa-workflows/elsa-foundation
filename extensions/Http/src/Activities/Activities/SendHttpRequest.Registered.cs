extern alias ActivityContracts;

using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Http.Constants;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Registered = ActivityContracts::Elsa.Activities;
using Native = Kernel.Native;

namespace Elsa.Activities.Http.Activities;

public sealed partial class SendHttpRequest
{
    internal const string GuardedClientName = "Elsa.Activities.Http.GuardedSend";
    private const int GuardedDefaultTimeoutMilliseconds = 60_000;
    private const string IdempotencyKeyHeader = "Idempotency-Key";
    private const string NullInputRefusedCode = "VF-ACT-004";
    private const int MaxResponseBytes = 256 * 1_024;
    private static readonly HashSet<string> CredentialHeaders =
        new(["authorization", "proxy-authorization", "cookie", "x-api-key"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ReturnedCredentials =
        new(["set-cookie", "set-cookie2", "authorization", "proxy-authorization", "x-api-key"], StringComparer.OrdinalIgnoreCase);
    private static readonly Encoding[] MarkedEncodings = [Encoding.UTF8, Encoding.UTF32, Encoding.Unicode, Encoding.BigEndianUnicode];

    internal static RuntimeActivityRegistration GuardedRegistration { get; } = new(typeof(SendHttpRequest))
    {
        PersistedFrameType = "Kernel.Native.SendHttpRequest",
        LegacyLiteralInputAdapters = new Dictionary<string, RuntimeLiteralInputAdapter>(StringComparer.Ordinal)
        {
            [nameof(Connection)] = new(NormalizeConnection,
                "On this host this input takes a literal Connection reference. Select the Connection directly.")
        }
    };

    // Preserve the name-only input in queued job material. The authored reference can also carry its declared type.
    private static JsonNode? NormalizeConnection(JsonNode? value) => value switch
    {
        JsonValue scalar when Text(scalar) is { } name && !string.IsNullOrWhiteSpace(name) => JsonValue.Create(name),
        JsonObject reference when Text(reference["connection"]) is { } name && !string.IsNullOrWhiteSpace(name)
            && (reference["type"] is null || string.Equals(Text(reference["type"]), "http", StringComparison.OrdinalIgnoreCase))
            => JsonValue.Create(name),
        _ => null
    };

    internal static Registered.IActivity CreateGuardedInvocation(IServiceProvider services) => new GuardedInvocation(
        ActivatorUtilities.CreateInstance<SendHttpRequest>(services), services.GetService<WorkflowConnectionAdmission>(),
        services.GetService<IWorkflowExecutionPartitionAccessor>());

    // Use standard invocation input hydration while retaining the committed JSON shape for the transport guard.
    // The extra bindings are only for previously queued Core jobs. The catalog still describes SendHttpRequest.
    private sealed class GuardedInvocation(SendHttpRequest activity, WorkflowConnectionAdmission? admission,
        IWorkflowExecutionPartitionAccessor? partition) : Registered.IActivity
    {
        [Registered.ActivityInput] public JsonElement? Url { get; set; }
        [Registered.ActivityInput] public JsonElement? Method { get; set; }
        [Registered.ActivityInput] public JsonElement? Content { get; set; }
        [Registered.ActivityInput] public JsonElement? ContentType { get; set; }
        [Registered.ActivityInput] public JsonElement? RequestHeaders { get; set; }
        [Registered.ActivityInput, Registered.ActivityConnection(ConnectionType = "http")] public JsonElement? Connection { get; set; }
        [Registered.ActivityInput] public JsonElement? ExpectedStatusCodes { get; set; }
        [Registered.ActivityInput] public JsonElement? Timeout { get; set; }
        [Registered.ActivityInput] public JsonElement? Body { get; set; }
        [Registered.ActivityInput] public JsonElement? Headers { get; set; }
        [Registered.ActivityInput] public JsonElement? DesignerResult { get; set; }

        public ValueTask<Registered.ActivityTransition> ExecuteAsync(Registered.ActivityExecutionContext context)
        {
            var inputs = new JsonObject();
            Add(nameof(Url), Url);
            Add(nameof(Method), Method);
            Add(nameof(Content), Content);
            Add(nameof(ContentType), ContentType);
            Add(nameof(RequestHeaders), RequestHeaders);
            Add(nameof(Connection), Connection);
            Add(nameof(ExpectedStatusCodes), ExpectedStatusCodes);
            Add(nameof(Timeout), Timeout);
            Add(nameof(Body), Body);
            Add(nameof(Headers), Headers);
            var tenant = admission is { Applies: true } && Connection is { ValueKind: JsonValueKind.String }
                ? partition?.Current.Value : null;
            return activity.ExecuteGuardedAsync(inputs, tenant, context.EffectKey, context.CancellationToken);

            void Add(string name, JsonElement? value)
            {
                if (value is { } json) inputs.Add(name, JsonNode.Parse(json.GetRawText()));
            }
        }
    }

    private async ValueTask<Registered.ActivityTransition> ExecuteGuardedAsync(JsonObject inputs,
        string? admittedConnectionTenant, string effectKey, CancellationToken cancellationToken)
    {
        if (inputs.ContainsKey(nameof(Url)) && inputs[nameof(Url)] is null)
            return RefuseNull(nameof(Url));
        if (inputs.ContainsKey(nameof(Method)) && inputs[nameof(Method)] is null)
            return RefuseNull(nameof(Method));
        foreach (var input in new[] { nameof(Method), nameof(ContentType), nameof(Connection) })
            if (inputs[input] is { } value && Text(value) is null)
                return InvalidRequest(input, "Use a text value.");
        if (!Native.ActivityTimeouts.TryParse(inputs[nameof(Timeout)], Native.ActivityTimeouts.MaxTimeout, out var timeout))
            return InvalidRequest(nameof(Timeout), "Use milliseconds or a time span of at most a day.");
        if (!TryStatusCodes(inputs[nameof(ExpectedStatusCodes)], out var expected))
            return InvalidRequest(nameof(ExpectedStatusCodes), "Use HTTP status codes between 100 and 599.");

        using var request = new HttpRequestMessage();
        if (ConfigureRequest(request, inputs, effectKey) is { } invalid)
            return InvalidRequest(invalid.Input, invalid.Message);

        var connection = Text(inputs[nameof(Connection)]);
        var usesConnection = connection is { Length: > 0 };
        var mask = usesConnection ? guardedSecretMask : null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout ?? TimeSpan.FromMilliseconds(GuardedDefaultTimeoutMilliseconds));
        try
        {
            if (usesConnection &&
                (mask is null || admittedConnectionTenant is null || guardedConnectionApplier is null ||
                 !await ApplyGuardedConnectionAsync(request, connection!, admittedConnectionTenant, guardedConnectionApplier, mask, effectKey, deadline.Token)))
                return Fault("http.connection.unavailable", "The job could not apply its bound HTTP Connection.");

            deadline.Token.ThrowIfCancellationRequested();
            using var client = httpClientFactory.CreateClient(GuardedClientName);
            var sent = request.RequestUri;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.RequestMessage?.RequestUri is { } answered && answered != sent)
                return Fault("http.client.redirects", "The HTTP client followed a redirect. Use a client that keeps redirects disabled.");

            var headers = GuardedHeaders(response, mask, effectKey);
            var status = (int)response.StatusCode;
            var (body, oversized, charset) = await ReadGuardedBodyAsync(response, deadline.Token);
            if (charset is not null)
                return Fault("http.response.invalid", mask is null
                    ? $"The response names the charset '{charset}', which this host cannot read."
                    : "The response names a charset this host cannot read.");
            if (oversized)
                return Completed(HttpActivityOutcomes.ResponseTooLarge, status, headers: headers);

            var outcome = expected.Count == 0
                ? response.IsSuccessStatusCode ? "Done" : HttpActivityOutcomes.Failed
                : expected.Contains(status) ? status.ToString(CultureInfo.InvariantCulture) : HttpActivityOutcomes.UnmatchedStatusCode;
            return Completed(outcome, status, mask?.Mask(effectKey, body!) ?? body, headers);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Completed(HttpActivityOutcomes.Timeout);
        }
        catch (Exception transport) when (transport is HttpRequestException or IOException or InvalidDataException && !cancellationToken.IsCancellationRequested)
        {
            return Completed(HttpActivityOutcomes.Failed);
        }
        catch (Exception) when (mask is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Fault("http.connection.response.invalid", "The job could not read a safe bound HTTP response.");
        }
        finally
        {
            mask?.Release(effectKey);
        }

    }

    private static string? Text(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;

    private static Registered.ActivityTransition InvalidRequest(string input, string message) =>
        Fault("http.request.invalid", InvalidRequestMessage(input, message));

    private static string InvalidRequestMessage(string input, string message) => $"The HTTP input '{input}' is invalid. {message}";

    private static Registered.ActivityTransition Fault(string code, string message) =>
        new(Registered.ActivityTransitionKind.Fault, Fault: new Registered.ActivityFault(code, message));

    private static Registered.ActivityTransition RefuseNull(string input) =>
        Fault(NullInputRefusedCode, $"{NullInputRefusedCode}: SendHttpRequest's input '{input}' does not accept null.");

    private static Registered.ActivityTransition Completed(string outcome, int? status = null, string? body = null,
        IDictionary<string, string[]>? headers = null) =>
        new(Registered.ActivityTransitionKind.Complete,
            JsonConversionContract.For(typeof(SendHttpRequestResult))
                .Write(new SendHttpRequestResult(status, body, headers), typeof(SendHttpRequestResult)), outcome);

    private static async ValueTask<bool> ApplyGuardedConnectionAsync(HttpRequestMessage request, string connection, string tenant,
        IWorkflowHttpConnectionApplier applier, IRuntimeSecretMask mask, string executionId, CancellationToken cancellationToken)
    {
        var key = request.Headers.NonValidated[IdempotencyKeyHeader].ToArray();
        try { await applier.ApplyAsync(request, connection, tenant, mask, executionId, cancellationToken); }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception) { return false; }
        return request.Headers.NonValidated.TryGetValues(IdempotencyKeyHeader, out var applied) &&
            key.SequenceEqual(applied, StringComparer.Ordinal);
    }

    private static bool TryStatusCodes(JsonNode? input, out HashSet<int> codes)
    {
        codes = [];
        var values = input switch { null => [], JsonArray array => array.ToArray(), _ => [input] };
        foreach (var value in values)
        {
            var text = value is JsonValue scalar ? scalar.GetValueKind() switch
            {
                JsonValueKind.Number => scalar.ToJsonString(),
                JsonValueKind.String => scalar.GetValue<string>(),
                _ => null
            } : null;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var code) || code is < 100 or > 599)
                return false;
            codes.Add(code);
        }

        return true;
    }

    private static (string Input, string Message)? ConfigureRequest(HttpRequestMessage request, JsonObject inputs, string effectKey)
    {
        var url = Text(inputs[nameof(Url)]) ?? "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target) || target.Scheme is not ("http" or "https"))
            return (nameof(Url), "Use an absolute HTTP or HTTPS URL.");
        request.RequestUri = target;

        var method = Text(inputs[nameof(Method)]) ?? "GET";
        try { request.Method = new HttpMethod(method); }
        catch (FormatException) { return (nameof(Method), "Use a valid HTTP method."); }

        var hasContent = inputs.TryGetPropertyValue(nameof(Content), out var content) || inputs.TryGetPropertyValue("Body", out content);
        var contentType = inputs.TryGetPropertyValue(nameof(ContentType), out var media)
            ? Text(media)
            : hasContent ? "text/plain" : null;
        MediaTypeHeaderValue? mediaType = null;
        if (contentType is not null && !MediaTypeHeaderValue.TryParse(contentType, out mediaType))
            return (nameof(ContentType), "Use a valid media type.");
        var plain = content is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;
        if (content is not null && plain != "")
        {
            mediaType ??= new MediaTypeHeaderValue(plain is null ? "application/json" : "text/plain");
            if (!TryResolveCharset(mediaType, out var encoding))
                return (nameof(ContentType), "Use a charset this host encodes.");
            request.Content = new StringContent(plain ?? content.ToJsonString(), encoding);
            request.Content.Headers.ContentType = mediaType;
        }

        var value = inputs.TryGetPropertyValue(nameof(RequestHeaders), out var headers) ? headers : inputs["Headers"];
        if (value is not (null or JsonObject))
            return (nameof(RequestHeaders), "The request headers must be an object.");
        foreach (var (name, header) in (JsonObject?)value ?? [])
        {
            if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
                return (nameof(RequestHeaders), "The body's media type is the ContentType input, not a header.");
            if (CredentialHeaders.Contains(name))
                return (nameof(RequestHeaders), "A credential header must be supplied by a Connection, which the host resolves when the job runs.");

            var line = header is JsonValue item ? item.GetValueKind() switch
            {
                JsonValueKind.String => item.GetValue<string>(),
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => item.ToJsonString(),
                _ => null
            } : null;
            if (line is null || line.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0 ||
                !request.Headers.TryAddWithoutValidation(name, line) && request.Content?.Headers.TryAddWithoutValidation(name, line) != true)
                return (nameof(RequestHeaders), "Use valid request headers with string, number or boolean values.");
        }

        if (!request.Headers.Contains(IdempotencyKeyHeader))
            request.Headers.TryAddWithoutValidation(IdempotencyKeyHeader, effectKey);
        return null;
    }

    private static IDictionary<string, string[]> GuardedHeaders(HttpResponseMessage response, IRuntimeSecretMask? mask, string invocation)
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

    private static async Task<(string? Body, bool Oversized, string? UnknownCharset)> ReadGuardedBodyAsync(HttpResponseMessage response,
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
