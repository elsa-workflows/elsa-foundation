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
        var redirectUri = options.Value.GetOAuthRedirectUri()
            ?? throw new OAuthAuthorizationException(
                "Set Elsa:Connections:PublicBaseUrl to an absolute HTTP or HTTPS URL without user information.");
        return Task.FromResult(new OAuthRedirectUriResponse { RedirectUri = redirectUri });
    }
}
