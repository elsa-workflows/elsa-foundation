using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Elsa.Activities.Http.Responding;
using Elsa.Activities.Http.Routing;
using Elsa.Api.AspNetCore;
using Elsa.Serialization.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Elsa.Activities.Http.Receiving;

/// <summary>Matches authored module routes and sends their bounded payload through the generic request port.</summary>
internal sealed class HttpWorkflowRequestHandler(
    HttpWorkflowTriggerIndex index, HttpWorkflowDelivery delivery, HttpEndpointAuthorization authorization,
    WorkflowHttpEndpointSettings settings, TimeProvider? time = null)
{
    private const int MaxPayloadBytes = 15 * 1024 * 1024;

    internal static string BasePath(WorkflowHttpEndpointSettings settings)
    {
        var path = "/" + settings.BasePath.Trim().Trim('/');
        if (path == "/" || path.IndexOfAny(['?', '#', '%', '{', '}']) >= 0)
            throw new InvalidOperationException("Workflow HTTP endpoints require a dedicated decoded base path below the root.");
        if (settings.MaxRequestBodyBytes <= 0 || settings.MaxRequestBodyBytes == long.MaxValue)
            throw new InvalidOperationException("Workflow HTTP endpoints require a positive request body limit below Int64.MaxValue.");
        return path;
    }

    internal async Task HandleAsync(HttpContext context, string basePath)
    {
        var request = context.Request;
        var clientAborted = context.RequestAborted;
        var sent = SentPath(context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? request.Path.ToUriComponent());
        if (!sent.StartsWith(basePath, StringComparison.OrdinalIgnoreCase) ||
            sent.Length != basePath.Length && sent[basePath.Length] != '/' ||
            index.Match(request.Method, sent[basePath.Length..]) is not { } match)
        {
            await TextAsync(context.Response, 404, "no workflow serves this route", clientAborted);
            return;
        }

        var route = match.Route;
        var timeout = route.Options.RequestTimeout is { } authored && authored < settings.SyncRequestTimeout
            ? authored : settings.SyncRequestTimeout;
        var deadline = (time ?? TimeProvider.System).GetUtcNow() + timeout;
        var started = Stopwatch.GetTimestamp();
        using var drop = CancellationTokenSource.CreateLinkedTokenSource(clientAborted);
        drop.CancelAfter(timeout);
        context.RequestAborted = drop.Token;
        try
        {
            if (route.Options.Protection is { } protection && !await authorization.AuthorizeAsync(context, protection)) return;

            var decoded = (request.PathBase + request.Path).Value ?? "";
            var path = decoded.StartsWith(basePath, StringComparison.OrdinalIgnoreCase) ? decoded : sent;
            var result = await HttpWorkflowRequestReader.ReadAsync(request, match, path[basePath.Length..].Trim('/'),
                settings.MaxRequestBodyBytes, drop.Token);
            if (result.Refusal is { } refusal)
            {
                if (refusal.Upload)
                {
                    context.Response.StatusCode = refusal.StatusCode;
                    await context.Response.WriteAsJsonAsync(new { message = refusal.Message }, drop.Token);
                }
                else await TextAsync(context.Response, refusal.StatusCode, refusal.Message, drop.Token);
                return;
            }

            JsonElement payload;
            try { payload = JsonSerializer.SerializeToElement(result.Request, JsonBaseline.Options); }
            catch (JsonException)
            {
                // Parsing accepts half a surrogate pair ("\ud800") and one level of nesting more than fits in the message.
                await TextAsync(context.Response, 400, "the request body holds JSON that a workflow message cannot", drop.Token);
                return;
            }
            if (Encoding.UTF8.GetByteCount(payload.GetRawText()) > MaxPayloadBytes)
            {
                await TextAsync(context.Response, 413, $"the request is over the {MaxPayloadBytes:N0} bytes a workflow message can hold", drop.Token);
                return;
            }
            if (Stopwatch.GetElapsedTime(started) >= timeout) throw new RequestTimeoutException();

            var reply = await delivery.RequestAsync(match, payload, deadline, drop.Token);
            if (reply.Status == EventReplyStatus.TimedOut) throw new RequestTimeoutException();
            await WriteReplyAsync(context.Response, reply, route.Options.ResponseMode == ResponseMode.Async, drop.Token);
        }
        catch (OperationCanceledException) when (clientAborted.IsCancellationRequested)
        {
            // A disconnected client receives no synthetic response.
        }
        catch (OperationCanceledException error) when (drop.IsCancellationRequested)
        {
            await FinishTimeoutAsync(context, clientAborted, error);
        }
        catch (RequestTimeoutException error)
        {
            await FinishTimeoutAsync(context, clientAborted, error);
        }
        finally
        {
            context.RequestAborted = clientAborted;
        }
    }

    private static async Task WriteReplyAsync(HttpResponse response, EventReply reply, bool admissionOnly, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var answer = HttpWorkflowResponse.Present(reply, admissionOnly);
        foreach (var (header, values) in answer.Headers) response.Headers[header] = values;
        response.StatusCode = answer.StatusCode;
        if (answer.Body is not { } body) return;
        response.ContentType = answer.ContentType;
        await response.WriteAsync(body, token);
    }

    private static Task TextAsync(HttpResponse response, int status, string message, CancellationToken token)
    {
        response.StatusCode = status;
        response.ContentType = "text/plain; charset=utf-8";
        return response.WriteAsync(message, token);
    }

    private async Task FinishTimeoutAsync(HttpContext context, CancellationToken clientAborted, Exception cause)
    {
        if (clientAborted.IsCancellationRequested) return;
        context.RequestAborted = clientAborted;
        if (context.Response.HasStarted)
        {
            context.Abort();
            return;
        }
        context.Response.Clear();
        var fault = new TimeoutException("The HTTP endpoint request timeout elapsed before the response completed.", cause);
        try { await settings.HandleTimeoutAsync(context, fault, clientAborted); }
        catch (OperationCanceledException) when (clientAborted.IsCancellationRequested) { }
    }

    private static string SentPath(string target)
    {
        var path = target.Split('?', 2)[0];
        if (path is not ['/', ..] && path.IndexOf("://", StringComparison.Ordinal) is var scheme and >= 0)
            path = path.IndexOf('/', scheme + 3) is var start and >= 0 ? path[start..] : "/";
        var kept = new List<string>();
        foreach (var segment in path.Split('/'))
            if (segment == "..") { if (kept.Count > 1) kept.RemoveAt(kept.Count - 1); }
            else if (segment != ".") kept.Add(segment);
        return string.Join('/', kept);
    }

    private sealed class RequestTimeoutException : TimeoutException { }
}
