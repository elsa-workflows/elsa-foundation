using Elsa.Api.AspNetCore;
using Elsa.Connections.Core;
using Elsa.Connections.Core.OAuth;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Connections.OAuth;

[Get(ConnectionsOptions.OAuthCallbackPath)]
[AllowPublic("oauth-callback", "The authorization server redirects a browser here; the handler that claims the callback checks its state.")]
internal sealed class OAuthCallbackEndpoint(IEnumerable<IOAuthCallbackHandler> handlers) : ApiEndpointWithResult<OAuthCallbackQuery, OAuthCallbackBody>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ConnectionsOAuthCallback";
    }

    public override async Task<EndpointResult<OAuthCallbackBody>> HandleAsync(OAuthCallbackQuery query, CancellationToken cancellationToken)
    {
        var request = new OAuthCallbackRequest(query.Code, query.State, query.Error, query.ErrorDescription);
        foreach (var handler in handlers)
        {
            if (await handler.TryHandleAsync(request, cancellationToken) is { } handled)
                return EndpointResult.Status(handled.StatusCode, new OAuthCallbackBody(handled.Status, handled.Message));
        }

        return EndpointResult.Status(
            StatusCodes.Status400BadRequest,
            new OAuthCallbackBody("unhandled", "No OAuth authentication scheme handled this callback."));
    }
}
