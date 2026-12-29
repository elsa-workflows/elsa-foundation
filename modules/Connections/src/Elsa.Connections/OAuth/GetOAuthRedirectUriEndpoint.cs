using Elsa.Connections.Core;
using Elsa.Foundation.Identity.Authorization;
using Microsoft.Extensions.Options;
using MinimalEndpoints;

namespace Elsa.Connections.OAuth;

[Get("/connections/{name}/oauth-redirect-uri")]
[RequirePermission(ConnectionsPermissions.Manage)]
internal sealed class GetOAuthRedirectUriEndpoint(IOptions<ConnectionsOptions> options) : ApiEndpointWithoutRequest<OAuthRedirectUriResponse>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ConnectionsOAuthRedirectUri";
    }

    public override Task<OAuthRedirectUriResponse> HandleAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.PublicBaseUrl))
            throw new OAuthAuthorizationException("Elsa:Connections:PublicBaseUrl must be configured before an OAuth redirect URI can be issued.");

        var origin = options.Value.PublicBaseUrl.TrimEnd('/');
        return Task.FromResult(new OAuthRedirectUriResponse { RedirectUri = origin + ConnectionsApi.OAuthCallbackPath });
    }
}
