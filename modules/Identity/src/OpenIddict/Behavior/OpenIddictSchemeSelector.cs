using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using OpenIddict.Abstractions;
using OpenIddict.Validation.AspNetCore;

namespace Elsa.Foundation.Identity.OpenIddict;

/// <summary>
/// Picks the concrete authentication scheme for a request behind the
/// <see cref="OpenIddictIdentityDefaults.SelectorScheme"/> policy scheme:
/// <list type="bullet">
/// <item>A bearer token (in the <c>Authorization</c> header or, without one, in the <c>access_token</c> query parameter,
/// the only place where a browser WebSocket can send it) that is first-party (issuer matches
/// <see cref="OpenIddictIdentityOptions.Issuer"/>, or unparseable) → the OpenIddict validation handler.</item>
/// <item>A bearer token with a foreign issuer → <see cref="OpenIddictIdentityOptions.ExternalBearerScheme"/>
/// (the external-OIDC JwtBearer scheme), when that scheme is registered. That scheme reads the header only.</item>
/// <item>No bearer but the identity cookie present → <see cref="OpenIddictIdentityOptions.InteractiveScheme"/>,
/// when registered.</item>
/// <item>Anything else → the OpenIddict validation handler, whose challenge is a clean 401.</item>
/// </list>
/// Forward targets from other modules are referenced by name only and verified against the scheme provider
/// before use, so this module composes with — but never depends on — the OIDC and cookie modules.
/// </summary>
internal static class OpenIddictSchemeSelector
{
    private const string BearerPrefix = "Bearer ";

    public static string SelectScheme(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptions<OpenIddictIdentityOptions>>().Value;

        // A token beats the cookie wherever it is sent. A SignalR client sends it in the header to negotiate and in the query
        // to connect, and SignalR refuses the connection when those two requests don't have the same identity (since ASP.NET Core 10.0.16).
        if (FindBearerToken(context.Request) is { } token)
        {
            if (!IsLocallyIssued(token, options.Issuer) && IsRegistered(context, options.ExternalBearerScheme))
                return options.ExternalBearerScheme;

            return OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
        }

        if (context.Request.Cookies.ContainsKey(options.InteractiveCookieName) && IsRegistered(context, options.InteractiveScheme))
            return options.InteractiveScheme;

        return OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
    }

    private static string? FindBearerToken(HttpRequest request)
    {
        var authorization = request.Headers.Authorization.ToString();
        if (authorization.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
            return authorization[BearerPrefix.Length..].Trim();

        var token = request.Query[OpenIddictConstants.Parameters.AccessToken].ToString();
        return token.Length > 0 ? token : null;
    }

    private static bool IsLocallyIssued(string token, string issuer)
    {
        try
        {
            var jwt = new JsonWebToken(token);
            return string.Equals(jwt.Issuer, new Uri(issuer, UriKind.Absolute).AbsoluteUri, StringComparison.Ordinal);
        }
        catch
        {
            // Deliberately broad — this is a fail-closed routing boundary: any value that will not parse as a
            // JWT (opaque/garbage, or a SecurityTokenMalformedException from the parser) must route to the local
            // validation handler for a clean 401. A narrower filter risks letting an unforeseen parse-exception
            // type escape onto the auth hot path as a 500, so anything unparseable is treated as locally issued.
            return true;
        }
    }

    private static bool IsRegistered(HttpContext context, string scheme)
    {
        // The default scheme provider is an in-memory lookup that completes synchronously.
        var schemes = context.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>();
        return schemes.GetSchemeAsync(scheme).GetAwaiter().GetResult() is not null;
    }
}
