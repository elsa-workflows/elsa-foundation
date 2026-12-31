using Elsa.Api.AspNetCore;
using MinimalEndpoints;
using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Core.Ownership;
using Elsa.Foundation.Identity.Api.Constants;
using Elsa.Foundation.Identity.Api.Models;
using Elsa.Primitives.Exceptions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Elsa.Foundation.Identity.Api;

/// <summary>Maps the provider-neutral Foundation Identity protocol using ordinary ASP.NET Core endpoints.</summary>
public static class FoundationIdentityApi
{
    private const string PublicCategory = "identity-protocol";
    private const string PublicReason = "Provider-neutral identity protocol entry point.";

    public static void MapFoundationIdentityApi(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var owner = typeof(FoundationIdentityApiFeature).Assembly.GetName().Name
            ?? throw new InvalidOperationException("The Foundation Identity API assembly has no name.");

        // The published operation ids predate the naming scheme, the tag is the literal "Identity",
        // the public entry points document no auth responses, and the flows own challenges,
        // sign-outs, and bare failure statuses — so the surface stays on the group's raw seam.
        var api = endpoints.MapEndpointGroup(owner, FoundationIdentityApiJsonContext.WireContext, tag: "Identity");

        api.MapUnboundOperation("GET", Route("bootstrap"), "Bootstrap",
                typeof(IdentityBootstrapResponse), StatusCodes.Status200OK, null, HandleBootstrapAsync,
                name: "FoundationIdentityBootstrap", documentAuthResponses: false, containFailures: false)
            .AllowPublic(PublicCategory, PublicReason);

        api.MapUnboundOperation("GET", Route("capabilities"), "Capabilities",
                typeof(IdentityCapabilitiesResponse), StatusCodes.Status200OK, null, HandleCapabilitiesAsync,
                name: "FoundationIdentityCapabilities", containFailures: false)
            .RequirePermission(DefaultIdentityPermissionKeys.IdentityProvidersRead);

        api.MapUnboundOperation("GET", Route("session"), "Session",
                typeof(AuthSession), StatusCodes.Status200OK, null, HandleSessionAsync,
                name: "FoundationIdentitySession", documentAuthResponses: false, containFailures: false)
            .AllowPublic(PublicCategory, PublicReason);

        api.MapUnboundOperation("GET", Route("token"), "Token",
                typeof(AccessTokenResponse), StatusCodes.Status200OK, null, HandleTokenAsync,
                name: "FoundationIdentityToken", documentAuthResponses: false, containFailures: false)
            .WithMetadata(new ProducesResponseTypeMetadata(StatusCodes.Status401Unauthorized, typeof(void), []))
            .AllowPublic(PublicCategory, PublicReason);

        api.MapUnboundOperation("GET", Route("challenge/{provider}"), "Challenge",
                null, StatusCodes.Status200OK, null, HandleChallengeAsync,
                name: "FoundationIdentityChallenge", documentAuthResponses: false, containFailures: false)
            .AllowCookieRedirect()
            .AllowPublic(PublicCategory, PublicReason);

        api.MapUnboundOperation("POST", Route("logout/{provider}"), "Logout",
                null, StatusCodes.Status204NoContent, null, HandleLogoutAsync,
                name: "FoundationIdentityLogout", documentAuthResponses: false, containFailures: false)
            .AllowPublic(PublicCategory, PublicReason);

        api.MapUnboundOperation("POST", Route("refresh"), "Refresh",
                typeof(TokenRefreshResult), StatusCodes.Status200OK, null, HandleRefreshAsync,
                name: "FoundationIdentityRefresh", documentAuthResponses: false, containFailures: false)
            .WithMetadata(
                new AcceptsMetadata(["application/json"], typeof(RefreshTokenRequest), false),
                new ProducesResponseTypeMetadata(StatusCodes.Status400BadRequest, typeof(void), []),
                new ProducesResponseTypeMetadata(StatusCodes.Status401Unauthorized, typeof(void), []))
            .AllowPublic(PublicCategory, PublicReason);
    }

    private static async Task HandleBootstrapAsync(HttpContext context)
    {
        var ownership = await context.RequestServices.GetRequiredService<IOwnershipModeProvider>()
            .GetAsync(cancellationToken: context.RequestAborted);
        var providers = await context.RequestServices.GetRequiredService<IAuthenticationProviderResolver>()
            .ListAsync(context.RequestAborted);
        var response = new IdentityBootstrapResponse(
            ownership.Mode,
            providers.Select(x => new IdentityProviderResponse(
                x.Id, x.Kind, x.DisplayName, x.IsDefault, x.Enabled, x.Challenge)).ToList());

        await Results.Json(response, FoundationIdentityApiJsonContext.WireContext.IdentityBootstrapResponse).ExecuteAsync(context);
    }

    private static async Task HandleCapabilitiesAsync(HttpContext context)
    {
        var services = context.RequestServices;
        var ownership = await services.GetRequiredService<IOwnershipModeProvider>()
            .GetAsync(cancellationToken: context.RequestAborted);
        var providers = await services.GetRequiredService<IAuthenticationProviderResolver>()
            .ListAsync(context.RequestAborted);
        var capabilitiesResolver = services.GetRequiredService<IEffectiveCapabilitiesResolver>();
        var permissions = services.GetRequiredService<IPermissionCatalog>();
        var response = new IdentityCapabilitiesResponse(
            ownership.Mode,
            providers.Select(x => new IdentityProviderCapabilitiesResponse(
                x.Id,
                x.Kind,
                x.DisplayName,
                x.IsDefault,
                x.Enabled,
                capabilitiesResolver.Resolve(ownership, x.Capabilities))).ToList(),
            permissions.List().Select(x => new IdentityPermissionResponse(
                x.Key,
                x.DisplayName,
                x.Category,
                x.Description)).ToList());

        await Results.Json(response, FoundationIdentityApiJsonContext.WireContext.IdentityCapabilitiesResponse).ExecuteAsync(context);
    }

    private static async Task HandleSessionAsync(HttpContext context)
    {
        var session = await context.RequestServices.GetRequiredService<IAuthSessionService>()
            .GetAsync(context.User, context.RequestAborted);
        await Results.Json(session, FoundationIdentityApiJsonContext.WireContext.AuthSession).ExecuteAsync(context);
    }

    private static async Task HandleTokenAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        if (await IsFirstPartyBearerAsync(context))
        {
            await Results.Unauthorized().ExecuteAsync(context);
            return;
        }

        var principal = await AuthenticateInteractivePrincipalAsync(context);
        if (principal is null || !principal.Identities.Any(identity => identity.IsAuthenticated))
        {
            await Results.Unauthorized().ExecuteAsync(context);
            return;
        }

        // Never exchange an already-authenticated bearer (or any other ambient
        // principal) for a fresh token. The exchange is exclusively backed by
        // one of the explicitly configured interactive schemes above.
        context.User = principal;

        var normalizedValidator = context.RequestServices.GetRequiredService<NormalizedPrincipalValidator>();
        if (!normalizedValidator.TryGetNormalizedPrincipal(context.User, out var normalizedPrincipal))
        {
            await Results.Unauthorized().ExecuteAsync(context);
            return;
        }

        if (!context.RequestServices.GetRequiredService<ITokenSubjectResolver>().TryResolve(normalizedPrincipal, out var tokenSubject))
        {
            await Results.Unauthorized().ExecuteAsync(context);
            return;
        }

        var permissions = normalizedPrincipal.FindAll(IdentityClaimTypes.Permission)
            .Select(x => x.Value)
            .ToArray();
        var sessionIds = normalizedPrincipal.Claims.Where(claim => string.Equals(claim.Type, IdentityClaimTypes.SessionId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (sessionIds.Length > 1 || sessionIds.Length == 1 && sessionIds[0].Type != IdentityClaimTypes.SessionId)
        { await Results.Unauthorized().ExecuteAsync(context); return; }
        var result = await context.RequestServices.GetRequiredService<ITokenService>()
            .IssueAsync(
                new TokenIssueRequest(tokenSubject.UserId ?? tokenSubject.ProviderSubject!, tokenSubject.TenantId, permissions)
                { CanonicalUserId = tokenSubject.UserId, Provider = tokenSubject.Provider, SubjectIssuer = tokenSubject.Issuer, SessionId = sessionIds.SingleOrDefault()?.Value,
                  SessionRoleIds = normalizedPrincipal.FindAll(IdentityClaimTypes.SessionRole).Select(claim => claim.Value).ToArray() },
                context.RequestAborted);

        await Results.Json(new AccessTokenResponse(result.AccessToken, result.ExpiresAt, result.RefreshToken), FoundationIdentityApiJsonContext.WireContext.AccessTokenResponse).ExecuteAsync(context);
    }

    private static async Task<bool> IsFirstPartyBearerAsync(HttpContext context)
    {
        var authorization = context.Request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        if (!authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var token = authorization[prefix.Length..].Trim();
        if (token.Length == 0)
            return false;

        var validation = await context.RequestServices.GetRequiredService<ITokenService>()
            .ValidateAsync(new TokenValidationRequest(token), context.RequestAborted);
        return validation.Succeeded;
    }

    private static async Task HandleChallengeAsync(HttpContext context)
    {
        var provider = RouteValue(context, "provider");
        var descriptor = await context.RequestServices.GetRequiredService<IAuthenticationProviderResolver>()
            .FindAsync(provider, allowGlobalFallback: true, cancellationToken: context.RequestAborted);
        if (descriptor?.Challenge is null)
        {
            await Results.NotFound().ExecuteAsync(context);
            return;
        }

        if (descriptor.Challenge.Method == "POST")
        {
            // Managed providers deliberately open the chooser on GET; only its antiforgery-protected
            // POST initiates authentication. Preferred providers never bypass that page.
            var url = descriptor.Challenge.Url;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var destination) ||
                destination.UserInfo.Length != 0 || destination.Scheme is not ("https" or "http"))
            { await Results.NotFound().ExecuteAsync(context); return; }
            await Results.Redirect(Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(url, "returnUrl", context.Request.Query["returnUrl"].FirstOrDefault() ?? "/")).ExecuteAsync(context);
            return;
        }

        await context.ChallengeAsync(
            descriptor.Challenge.Scheme ?? descriptor.Id,
            new AuthenticationProperties
            {
                RedirectUri = context.Request.Query["returnUrl"].FirstOrDefault() ?? "/"
            });
    }

    private static async Task HandleLogoutAsync(HttpContext context)
    {
        var provider = RouteValue(context, "provider");
        var services = context.RequestServices;
        var resolver = services.GetRequiredService<IAuthenticationProviderResolver>();
        AuthenticationProviderDescriptor? descriptor;
        try { descriptor = await resolver.FindAsync(provider, allowGlobalFallback: true, cancellationToken: context.RequestAborted); }
        catch (Exception exception) when (!(exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested))
        { descriptor = null; } // Catalog failure must not prevent an existing signed interactive session from signing out.
        var schemeName = descriptor?.Challenge?.Scheme ?? provider;
        var schemeRegistered = !string.IsNullOrEmpty(schemeName) &&
            await services.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync(schemeName) is not null;

        // The provider session being ended is the principal of the provider's own scheme, not the request's
        // selected principal: the selector prefers a bearer, which may name another subject than the session.
        // Revocation and invalidation act on that session, so beside a session a bearer never decides whose
        // tokens are revoked. Bearer-only, the bearer's own subject is signed out everywhere instead.
        var session = descriptor is null
            ? null
            : (schemeRegistered ? await AuthenticateSessionAsync(context, schemeName) : null) ?? context.User;

        // A managed connection can be disabled/retired after a cookie was issued. It disappears from
        // discovery, but its own signed interactive session must still be able to sign out.
        if (descriptor is null && await FindRetiredInteractiveSessionAsync(context, provider) is { } retired)
        {
            schemeName = retired.Scheme;
            schemeRegistered = true;
            session = retired.Principal;
        }
        if (!schemeRegistered && session is not null &&
            services.GetRequiredService<ITokenSubjectResolver>().TryResolve(session, out var signedSubject) && signedSubject.UserId is not null &&
            await FindInteractiveSessionForSubjectAsync(context, signedSubject) is { } interactive)
        {
            // A first-party bearer identifies its token issuer, while the browser cookie identifies the
            // original sign-in method. Clear that cookie only when its complete canonical subject matches.
            schemeName = interactive.Scheme;
            schemeRegistered = true;
            session = interactive.Principal;
        }

        // Revoke before invalidating: a revocation fault then leaves the session (cookie and security stamp)
        // intact, so a retry still authenticates as the subject and can revoke. The fault answers a bare 503,
        // which Studio reports as a failed sign-out, never a 204 that would leave live tokens behind.
        if (session is not null && !await TryRevokeSubjectTokensAsync(context, session))
        {
            await Results.StatusCode(StatusCodes.Status503ServiceUnavailable).ExecuteAsync(context);
            return;
        }

        var invalidator = session is null
            ? null
            : services.GetServices<IAuthenticationSessionInvalidator>().SingleOrDefault(candidate =>
                string.Equals(candidate.ProviderId, descriptor?.Id ?? provider, StringComparison.OrdinalIgnoreCase) ||
                schemeRegistered && string.Equals(candidate.AuthenticationScheme, schemeName, StringComparison.Ordinal));
        if (invalidator is not null)
            await invalidator.InvalidateAsync(new AuthenticationSessionInvalidationContext(session!), context.RequestAborted);

        if (schemeRegistered)
        {
            var handler = await services.GetRequiredService<IAuthenticationHandlerProvider>()
                .GetHandlerAsync(context, schemeName);
            if (handler is IAuthenticationSignOutHandler)
                await context.SignOutAsync(schemeName);
        }

        await Results.NoContent().ExecuteAsync(context);
    }

    // Revokes under the normalized principal's token subject, the one the token exchange issues under, so a stale tab
    // can neither refresh nor keep its bearer. An un-normalized principal, or one with no token subject, revokes
    // nothing: no token was issued under it. False when revocation faulted.
    private static async Task<bool> TryRevokeSubjectTokensAsync(HttpContext context, ClaimsPrincipal session)
    {
        var tokens = context.RequestServices.GetService<ITokenService>();
        if (tokens is null ||
            !context.RequestServices.GetRequiredService<NormalizedPrincipalValidator>().TryGetNormalizedPrincipal(session, out var principal) ||
            !context.RequestServices.GetRequiredService<ITokenSubjectResolver>().TryResolve(principal, out var subject))
            return true;

        try
        {
            await tokens.RevokeSubjectAsync(subject, context.RequestAborted);
            return true;
        }
        catch (Exception exception) when (!(exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested))
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(FoundationIdentityApi))
                .LogError(exception, "Sign-out could not revoke the subject's tokens; the session was left intact so the sign-out can be retried.");
            return false;
        }
    }

    private static async Task<ClaimsPrincipal?> AuthenticateSessionAsync(HttpContext context, string schemeName)
    {
        var result = await context.AuthenticateAsync(schemeName);
        return result.Succeeded ? result.Principal : null;
    }

    private static async Task<(string Scheme, ClaimsPrincipal Principal)?> FindRetiredInteractiveSessionAsync(HttpContext context, string provider)
    {
        var services = context.RequestServices;
        foreach (var scheme in services.GetRequiredService<IOptions<FoundationIdentityApiOptions>>().Value.InteractiveAuthSchemes)
        {
            if (await services.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync(scheme) is null ||
                await services.GetRequiredService<IAuthenticationHandlerProvider>().GetHandlerAsync(context, scheme) is not IAuthenticationSignOutHandler) continue;
            var principal = await AuthenticateSessionAsync(context, scheme);
            if (principal is null || !services.GetRequiredService<NormalizedPrincipalValidator>().TryGetNormalizedPrincipal(principal, out var normalized)) continue;
            var origins = normalized.FindAll(IdentityClaimTypes.Provider).ToArray();
            if (origins is { Length: 1 } && string.Equals(origins[0].Value, provider, StringComparison.OrdinalIgnoreCase)) return (scheme, principal);
        }
        return null;
    }

    private static async Task<(string Scheme, ClaimsPrincipal Principal)?> FindInteractiveSessionForSubjectAsync(HttpContext context, TokenSubject subject)
    {
        var services = context.RequestServices;
        foreach (var scheme in services.GetRequiredService<IOptions<FoundationIdentityApiOptions>>().Value.InteractiveAuthSchemes)
        {
            if (await services.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync(scheme) is null ||
                await services.GetRequiredService<IAuthenticationHandlerProvider>().GetHandlerAsync(context, scheme) is not IAuthenticationSignOutHandler) continue;
            var principal = await AuthenticateSessionAsync(context, scheme);
            if (principal is not null && services.GetRequiredService<ITokenSubjectResolver>().TryResolve(principal, out var current) && current == subject)
                return (scheme, principal);
        }
        return null;
    }

    private static async Task HandleRefreshAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        var (request, malformed) = await ReadJsonAsync(context, FoundationIdentityApiJsonContext.WireContext.RefreshTokenRequest);
        if (malformed)
            return;

        if (request is null || string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            await Results.Unauthorized().ExecuteAsync(context);
            return;
        }

        TokenRefreshResult result;
        try
        {
            result = await context.RequestServices.GetRequiredService<ITokenService>()
                .RefreshAsync(new TokenRefreshRequest(request.RefreshToken), context.RequestAborted);
        }
        catch (InvalidOperationException exception) when (!DatabaseFailures.IsTemporary(exception))
        {
            await Results.Unauthorized().ExecuteAsync(context);
            return;
        }

        await Results.Json(result, FoundationIdentityApiJsonContext.WireContext.TokenRefreshResult).ExecuteAsync(context);
    }

    private static async Task<(T? Value, bool Malformed)> ReadJsonAsync<T>(HttpContext context, JsonTypeInfo<T> typeInfo) where T : class
    {
        try
        {
            return (await context.Request.ReadFromJsonAsync(typeInfo, context.RequestAborted), false);
        }
        catch (JsonException)
        {
            await Results.BadRequest().ExecuteAsync(context);
            return (null, true);
        }
        catch (InvalidDataException)
        {
            await Results.BadRequest().ExecuteAsync(context);
            return (null, true);
        }
        catch (NotSupportedException)
        {
            await Results.BadRequest().ExecuteAsync(context);
            return (null, true);
        }
        catch (InvalidOperationException)
        {
            await Results.BadRequest().ExecuteAsync(context);
            return (null, true);
        }
    }

    private static async Task<ClaimsPrincipal?> AuthenticateInteractivePrincipalAsync(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptions<FoundationIdentityApiOptions>>().Value;
        var schemeProvider = context.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>();
        foreach (var scheme in options.InteractiveAuthSchemes)
        {
            if (await schemeProvider.GetSchemeAsync(scheme) is null)
                continue;

            var result = await context.AuthenticateAsync(scheme);
            if (!result.Succeeded || result.Principal is null)
                continue;

            return result.Principal;
        }

        return null;
    }

    private static string RouteValue(HttpContext context, string name) =>
        context.Request.RouteValues.TryGetValue(name, out var value) ? Convert.ToString(value) ?? string.Empty : string.Empty;

    private static string Route(string path) => "/" + IdentityRouteConstants.GetRoute(path);

}
