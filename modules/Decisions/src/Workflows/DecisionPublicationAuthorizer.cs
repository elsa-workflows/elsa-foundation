using Elsa.Decisions.Core;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;

namespace Elsa.Decisions.Workflows;

/// <summary>Checks the current publisher's access before loading a decision source for a workflow.</summary>
[ReplacementContract]
public interface IDecisionPublicationAuthorizer
{
    /// <summary>Require read and source access to the asset in this tenant. Throw when access is denied.</summary>
    Task EnsureAsync(string tenantId, string assetId, CancellationToken cancellationToken = default);
}

internal sealed class MissingPublicationAuthorizer : IDecisionPublicationAuthorizer
{
    public Task EnsureAsync(string tenantId, string assetId, CancellationToken cancellationToken = default) =>
        Task.FromException(new DecisionInvocationException("forbidden", "This host has no decision publication authorizer."));
}

internal sealed class HttpDecisionPublicationAuthorizer(IHttpContextAccessor context, IPermissionAuthorizationService authorization)
    : IDecisionPublicationAuthorizer
{
    public async Task EnsureAsync(string tenantId, string assetId, CancellationToken cancellationToken = default)
    {
        var principal = context.HttpContext?.User;
        if (principal?.Identity?.IsAuthenticated != true)
            throw Refused();

        foreach (var permission in new[] { DecisionPermissions.Read, DecisionPermissions.Source })
        {
            var result = await authorization.AuthorizeAsync(new(principal, permission, tenantId, assetId), cancellationToken);
            if (!result.Succeeded)
                throw Refused();
        }
    }

    private static DecisionInvocationException Refused() => new("forbidden", "The publisher cannot access this decision source.");
}
