using Elsa.Api.AspNetCore;
using Elsa.Connections.Core.OAuth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using static Elsa.Connections.ConnectionsHttp;

namespace Elsa.Connections.OAuth;

internal static class OAuthCallbackEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet(ConnectionsApi.OAuthCallbackPath, HandleAsync)
            .WithElsaJsonResponseHeaders()
            .WithName("ConnectionsOAuthCallback")
            .AllowAnonymous();

    private static async Task HandleAsync(HttpContext context)
    {
        var request = new OAuthCallbackRequest(
            Value(context.Request.Query, "code"),
            Value(context.Request.Query, "state"),
            Value(context.Request.Query, "error"),
            Value(context.Request.Query, "error_description"));

        foreach (var handler in context.RequestServices.GetServices<IOAuthCallbackHandler>())
        {
            var handled = await handler.TryHandleAsync(request, context.RequestAborted);
            if (handled is null)
                continue;

            await Json(new { status = handled.Status, message = handled.Message }, handled.StatusCode).ExecuteAsync(context);
            return;
        }

        await Json(
            new { status = "unhandled", message = "No OAuth authentication scheme handled this callback." },
            StatusCodes.Status400BadRequest).ExecuteAsync(context);
    }
}
