using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Activities.Http.Receiving;

/// <summary>Protects endpoints with the authentication schemes and authorization policies of the ASP.NET Core host.</summary>
/// <remarks>
/// Endpoints are published while the host runs, so the ASP.NET Core authorization middleware cannot read their protection from
/// endpoint metadata. This class takes the steps of that middleware for one request, with the same services.
/// </remarks>
internal sealed class HttpEndpointAuthorization(
    IAuthorizationPolicyProvider policies, IAuthenticationSchemeProvider schemes, ILogger<HttpEndpointAuthorization> logger)
{
    /// <summary>Why this host cannot protect an endpoint this way, or null when it can.</summary>
    internal async ValueTask<ActivityFault?> FindProblemAsync(HttpEndpointProtection protection) => (await ResolveAsync(protection)).Problem;

    /// <summary>Whether the caller may continue. If not, the response is already set.</summary>
    internal async ValueTask<bool> AuthorizeAsync(HttpContext context, HttpEndpointProtection protection)
    {
        // Publication checks this too, but a host can lose a policy or a scheme afterwards.
        var (policy, problem) = await ResolveAsync(protection);
        if (policy is null)
        {
            logger.LogError("Refused a request to {Path}, because this host cannot protect its endpoint: {Problem}", context.Request.Path, problem!.Message);
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return false;
        }

        var evaluator = context.RequestServices.GetRequiredService<IPolicyEvaluator>();
        var authentication = await evaluator.AuthenticateAsync(policy, context);
        var result = await evaluator.AuthorizeAsync(policy, authentication, context, context);
        if (result.Succeeded) return true;

        // Most callers are programs. The cookie sign-in of ASP.NET Core redirects them to a page, unless the endpoint of the request opts out.
        // Set here, because a request for a Test Run or a standalone trigger can have no endpoint.
        context.SetEndpoint(new Endpoint(requestDelegate: null, new EndpointMetadataCollection(
            [.. context.GetEndpoint()?.Metadata ?? [], new NoCookieRedirect()]), displayName: "Protected workflow endpoint"));
        await context.RequestServices.GetRequiredService<IAuthorizationMiddlewareResultHandler>()
            .HandleAsync(_ => Task.CompletedTask, context, policy, result);
        return false;
    }

    private async ValueTask<(AuthorizationPolicy? Policy, ActivityFault? Problem)> ResolveAsync(HttpEndpointProtection protection)
    {
        var named = protection.Policy is { } name ? await policies.GetPolicyAsync(name) : await policies.GetDefaultPolicyAsync();
        if (named is null)
            return (null, new("http.route.unknown-policy",
                $"This host has no authorization policy '{protection.Policy}'. Add it to the host, or choose a policy that the host has."));

        var subject = protection.Policy is null ? "The default authorization policy of this host" : $"Authorization policy '{protection.Policy}'";
        foreach (var scheme in named.AuthenticationSchemes)
            if (await schemes.GetSchemeAsync(scheme) is null)
                return (null, new("http.route.sign-in-unavailable",
                    $"{subject} uses authentication scheme '{scheme}', which this host does not have."));
        if (named.AuthenticationSchemes.Count == 0 &&
            (await schemes.GetDefaultAuthenticateSchemeAsync() is null || await schemes.GetDefaultChallengeSchemeAsync() is null))
            return (null, new("http.route.sign-in-unavailable",
                $"{subject} needs callers to sign in, but this host has no default scheme to authenticate and challenge them. Configure authentication, or turn off Authorize and clear Policy."));

        // A policy can permit anonymous callers, for example with an assertion. A protected endpoint never does.
        return (new AuthorizationPolicyBuilder(named).RequireAuthenticatedUser().Build(), null);
    }

    private sealed class NoCookieRedirect : IDisableCookieRedirectMetadata;
}
