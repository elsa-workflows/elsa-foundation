using System.Security.Claims;
using System.Text.Encodings.Web;
using Elsa.Activities.Http.Receiving;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Activities.Http.Tests;

/// <summary>A host with one way to sign in: a caller names its role in a header.</summary>
internal static class HttpEndpointAuthorizationFixture
{
    internal const string RoleHeader = "X-Test-Role";
    internal const string ClerksPolicy = "clerks";
    internal const string UnknownSchemePolicy = "unknown-scheme";
    internal const string CookieClerksPolicy = "cookie-clerks";
    internal const string CookieScheme = "cookie";

    internal static HttpEndpointAuthorization Create() => Services().BuildServiceProvider().GetRequiredService<HttpEndpointAuthorization>();

    internal static IServiceCollection Services(bool canSignIn = true)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(options =>
        {
            options.AddPolicy(ClerksPolicy, policy => policy.RequireRole("clerk"));
            options.AddPolicy(UnknownSchemePolicy, policy => policy.AddAuthenticationSchemes("unknown").RequireAuthenticatedUser());
            options.AddPolicy(CookieClerksPolicy, policy => policy.AddAuthenticationSchemes(CookieScheme).RequireRole("clerk"));
            // A policy without RequireAuthenticatedUser lets an anonymous caller in, unless the endpoint itself asks for one.
            options.AddPolicy("anyone", policy => policy.RequireAssertion(_ => true));
        });
        if (canSignIn)
            services.AddAuthentication("role-header").AddScheme<AuthenticationSchemeOptions, RoleHeaderHandler>("role-header", null).AddCookie(CookieScheme);
        else services.AddAuthentication();
        services.AddSingleton<HttpEndpointAuthorization>();
        return services;
    }

    internal static ClaimsPrincipal Caller(string role, string scheme) => new(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], scheme));

    private sealed class RoleHeaderHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers[RoleHeader].ToString() is not { Length: > 0 } role) return Task.FromResult(AuthenticateResult.NoResult());
            return Task.FromResult(AuthenticateResult.Success(new(Caller(role, Scheme.Name), Scheme.Name)));
        }
    }
}
