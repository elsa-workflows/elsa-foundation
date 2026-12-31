using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.OAuth;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Management;
using Elsa.Foundation.Identity.Authorization;
using Microsoft.Extensions.Options;
using MinimalEndpoints;

namespace Elsa.Connections.OAuth;

[Post("/connections/{name}/oauth/authorize")]
[RequirePermission(ConnectionsPermissions.Manage)]
[RequireTenant]
internal sealed class BeginOAuthAuthorizationEndpoint(IOptions<ConnectionsOptions> options, IConnectionRepository repository, IEnumerable<IOAuthAuthorizeBeginHandler> handlers) : ApiEndpoint<ConnectionByName, OAuthAuthorizeUrlResponse>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ConnectionsOAuthAuthorize";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override async Task<OAuthAuthorizeUrlResponse> HandleAsync(ConnectionByName request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.PublicBaseUrl))
            throw new OAuthAuthorizationException("Elsa:Connections:PublicBaseUrl must be configured before authorization can begin.");

        var tenantId = HttpContext.User.RequireTenantId();
        if (await repository.FindAsync(tenantId, ConnectionName.Normalize(request.Name), cancellationToken) is null)
            throw new ConnectionNotFoundException();

        try
        {
            foreach (var handler in handlers)
            {
                if (await handler.TryBeginAsync(new OAuthAuthorizeBeginRequest(tenantId, request.Name), cancellationToken) is { } begun)
                    return new OAuthAuthorizeUrlResponse { AuthorizationUrl = begun.AuthorizationUrl };
            }
        }
        catch (Exception exception) when (exception is ConnectionUnavailableException or InvalidOperationException and not ConnectionConflictException)
        {
            throw new OAuthAuthorizationException(exception.Message, exception);
        }

        throw new OAuthAuthorizationException("No authentication scheme started authorization for this connection.");
    }
}
