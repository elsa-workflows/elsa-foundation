using System.Text.Json;
using Elsa.AI.Api.Authorization;
using Elsa.AI.Core;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Turns;
using Elsa.Foundation.Identity.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using MinimalEndpoints;

namespace Elsa.AI.Api.Sessions;

/// <summary>
/// Runs the session's pending turn and streams its events. The caller learns about a refusal or a failed turn from an error event;
/// a session that can't be opened is answered like on any other route, so that the client sees when to retry.
/// </summary>
[Get("/_elsa/assistant/sessions/{sessionId}/stream")]
[RequirePermission(AssistantPermissionKeys.Use)]
internal sealed class StreamSessionEndpoint(IAssistantSessionService sessions, IAssistantStreamingService streaming, ILogger<StreamSessionEndpoint> logger) : ApiEndpoint
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "StreamSession";
        options.ResponseType = typeof(AssistantStreamEvent);
        options.SuccessContentType = "text/event-stream";
    }

    public override async Task HandleAsync(CancellationToken cancellationToken)
    {
        HttpContext.Response.ContentType = "text/event-stream";
        HttpContext.Response.Headers.CacheControl = "no-cache";
        HttpContext.Response.Headers.Connection = "keep-alive";
        HttpContext.Response.Headers["X-Accel-Buffering"] = "no";
        var sessionId = (string)HttpContext.GetRouteValue("sessionId")!;
        try
        {
            await sessions.RequireOwnedAsync(HttpContext.User, sessionId, cancellationToken);
        }
        catch (AssistantRefusedException refused)
        {
            await WriteErrorAsync(refused.Error, cancellationToken);
            return;
        }

        try
        {
            await foreach (var item in streaming.StreamAsync(sessionId, cancellationToken))
                await WriteAsync(item, cancellationToken);
        }
        catch (Exception failure) when (AssistantRefusal.Describe(failure) is { } error)
        {
            await WriteErrorAsync(error, cancellationToken);
        }
        catch (AssistantContributionException failure)
        {
            // The cause stays on the server; the client only learns what it can do.
            logger.LogError(failure, "Assistant disclosure {Operation} failed for session {SessionId}.", "stream", sessionId);
            await WriteErrorAsync(new("assistant.history.provenance_unavailable",
                "Complete disclosure history could not be retained or authorized. Recorded effects remain unchanged; retry when storage and authority are available.", 503), cancellationToken);
        }
    }

    private Task WriteErrorAsync(AssistantError error, CancellationToken cancellationToken) =>
        WriteAsync(new(AssistantProviderPrimitives.NewId(), AssistantStreamEventKind.Error, null, null, error, DateTimeOffset.UtcNow), cancellationToken);

    private async Task WriteAsync(AssistantStreamEvent item, CancellationToken cancellationToken)
    {
        await HttpContext.Response.WriteAsync($"data: {JsonSerializer.Serialize(item, AssistantSseJsonContext.WireContext.AssistantStreamEvent)}\n\n", cancellationToken);
        await HttpContext.Response.Body.FlushAsync(cancellationToken);
    }
}
