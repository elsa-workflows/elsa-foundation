using CShells.AspNetCore.Features;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Api;
using Elsa.Foundation.Identity.Api.Extensions;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Foundation.Identity.AspNetCoreIdentity;
using Elsa.Foundation.Identity.AspNetCoreIdentity.EntityFrameworkCore.DependencyInjection;
using Elsa.Foundation.Identity.Persistence.EntityFrameworkCore;
using Elsa.Foundation.Identity.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Foundation.Identity.OpenIddict;
using Elsa.Foundation.Identity.Tests.OpenIddict.VendorStore;
using Elsa.Foundation.Identity.OpenIddict.Extensions;
using Elsa.Foundation.Identity.Tests.AspNetCoreIdentity;
using Elsa.Workflows.Runtime.Core.Extensions;
using FastEndpoints;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using System.Text.Encodings.Web;

namespace Elsa.Foundation.Identity.Tests.Api;

/// <summary>
/// Shared HTTP host for the <c>GET /_elsa/identity/token</c> tests (plan C2). Composes the three landed
/// workstreams end to end over a private EF Core SQLite store and an in-memory OpenIddict vendor database: the ASP.NET Core Identity substrate + cookie
/// sign-in + <c>POST /_elsa/identity/login</c> (A), the OpenIddict issuance + bearer validation scheme (B),
/// and the explicit Foundation Identity Minimal API mapping (C). A single self-contained <c>/protected</c>
/// endpoint (default scheme = the OpenIddict selector) proves an issued bearer authenticates onward.
/// Disposed via <see cref="IAsyncDisposable"/> so each test class tears the host down.
/// </summary>
public sealed class TokenEndpointFixture : IAsyncDisposable
{
    private readonly IHost _host;

    private TokenEndpointFixture(IHost host) => _host = host;

    /// <summary>Builds, starts, and seeds a ready-to-use host.</summary>
    /// <remarks>
    /// Mapping the unrelated FastEndpoints canaries mutates process-global state, so the calling test class must join
    /// <see cref="FastEndpointsHostCollection"/>.
    /// </remarks>
    public static async Task<TokenEndpointFixture> StartAsync(Action<IServiceCollection>? configureServices = null, string? pathBase = null, string? routePrefix = null)
    {
        var databaseSuffix = Guid.NewGuid().ToString("n");

        var host = new HostBuilder()
            // The identity dev/demo features register a DevelopmentOrDemoGuard that hard-fails startup outside
            // the Development environment (HostBuilder defaults to Production). This composition legitimately
            // runs in dev/demo mode, so declare the Development environment.
            .UseEnvironment(Environments.Development)
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddElsaEndpoints();
                    services.AddLogging();
                    services.AddRouting();
                    services.AddOpenApi();
                    services.AddAuthorization();

                    // Workstream A: identity substrate + cookie sign-in + login endpoint (in dev/demo mode with
                    // an explicitly configured admin so we can log in through the real POST /login flow).
                    services.AddFoundationAspNetCoreIdentityEntityFrameworkCore(
                        new IdentityIamEntityFrameworkCoreOptions
                        {
                            Provider = "Sqlite",
                            ConnectionString = $"Data Source={Path.Join(Path.GetTempPath(), $"elsa-identity-{databaseSuffix}.db")};Pooling=False"
                        },
                        TestAdmin.SeedOptions(),
                        isDevelopmentOrDemo: true);

                    // Workstream B: OpenIddict issuance + bearer validation + selector default scheme. Explicitly
                    // select the bearer/cookie router because the identity-only default is registered first.
                    services.AddOpenIddictVendorForTests(
                        builder => builder.UseInMemoryDatabase($"openiddict-{databaseSuffix}"));
                    services.AddFoundationIdentityOpenIddict(options => options.IsDevelopmentOrDemo = true);
                    services.AddAuthentication(options =>
                    {
                        options.DefaultScheme = OpenIddictIdentityDefaults.SelectorScheme;
                        options.DefaultAuthenticateScheme = OpenIddictIdentityDefaults.SelectorScheme;
                        options.DefaultChallengeScheme = OpenIddictIdentityDefaults.SelectorScheme;
                    });

                    // Model an external JWT handler that authenticates a raw provider principal. The token
                    // exchange must reject this identity until a provider-owned projection normalizes it.
                    services.AddAuthentication()
                        .AddScheme<AuthenticationSchemeOptions, ForgedExternalAuthenticationHandler>(
                            ForgedExternalAuthenticationHandler.AuthenticationSchemeName, _ => { });

                    // Model the normalized external bearer the OIDC module publishes: a provider's own subject and
                    // tenant with the trusted marker and no Elsa user. The exchange accepts it as an interactive scheme.
                    services.AddNormalizedAuthenticationType(NormalizedExternalAuthenticationHandler.AuthenticationSchemeName);
                    services.AddAuthentication()
                        .AddScheme<AuthenticationSchemeOptions, NormalizedExternalAuthenticationHandler>(
                            NormalizedExternalAuthenticationHandler.AuthenticationSchemeName, _ => { });
                    services.Configure<FoundationIdentityApiOptions>(options =>
                        options.InteractiveAuthSchemes = [.. options.InteractiveAuthSchemes, NormalizedExternalAuthenticationHandler.AuthenticationSchemeName]);

                    // Workstream C: the provider-agnostic Api surface (token endpoint lives here).
                    services.AddFoundationIdentityApi();

                    services.AddFastEndpoints();
                    configureServices?.Invoke(services);
                });
                webHost.Configure(app =>
                {
                    if (pathBase is not null) app.UsePathBase(pathBase);
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapFastEndpoints(config =>
                        {
                            config.Security.PermissionsClaimType = IdentityClaimTypes.Permission;
                            config.Security.RoleClaimType = IdentityClaimTypes.Role;
                        });
                        Microsoft.AspNetCore.Routing.IEndpointRouteBuilder identityRoutes = routePrefix is null ? endpoints : endpoints.MapGroup(routePrefix);
                        ((IWebShellFeature)new FoundationIdentityApiFeature()).MapEndpoints(identityRoutes, null);
                        ((IWebShellFeature)new AspNetCoreIdentityFeature()).MapEndpoints(identityRoutes, null);
                        endpoints.MapOpenApi();
                        endpoints
                            .MapGet("/protected", context =>
                                context.Response.WriteAsync(context.User.FindFirst(IdentityClaimTypes.TenantId)?.Value ?? string.Empty))
                            .RequireAuthorization();
                        endpoints
                            .MapGet("/denied", () => Results.Ok())
                            .RequireAuthorization(policy => policy.RequireAssertion(_ => false));
                        endpoints
                            .MapGet("/permission-protected", () => Results.Ok())
                            .RequireAuthorization(new AuthorizeAttribute
                            {
                                AuthenticationSchemes = ForgedExternalAuthenticationHandler.AuthenticationSchemeName
                            })
                            .RequirePermission(DefaultIdentityPermissionKeys.IdentityUsersManage);
                    });
                });
            })
            .Build();

        // Materialize the vendor schema before startup so its hosted service can write.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OpenIddictIdentityDbContext>().Database.EnsureCreatedAsync();
            await scope.ServiceProvider.GetRequiredService<IdentityIamDbContext>().Database.EnsureCreatedAsync();
        }

        // Starting runs the registered hosted services (identity admin seeder + OpenIddict store init).
        await host.StartAsync();

        return new TokenEndpointFixture(host);
    }

    public HttpClient Client => _host.GetTestClient();

    public IServiceProvider Services => _host.Services;

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync();
        _host.Dispose();
    }
}

/// <summary>
/// A normalized external bearer, as <c>OidcBearerNormalizationEvents</c> publishes one: the provider's own subject,
/// the tenant, the provider and one trusted marker, and no Elsa user. The token names the provider and the subject.
/// </summary>
internal sealed class NormalizedExternalAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string AuthenticationSchemeName = "Elsa.Identity.Test.NormalizedExternal";
    private const string Prefix = "normalized-external:";

    public static string Token(string provider, string subject) => $"{Prefix}{provider}:{subject}";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var authorization = Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith($"Bearer {Prefix}", StringComparison.Ordinal))
            return Task.FromResult(AuthenticateResult.NoResult());

        var parts = authorization[("Bearer ".Length + Prefix.Length)..].Split(':', 2);
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, parts[1]),
            new Claim("sub", parts[1]),
            new Claim(IdentityClaimTypes.TenantId, AspNetCoreIdentityDefaults.DefaultTenantId),
            new Claim(IdentityClaimTypes.Provider, parts[0]),
            new Claim(IdentityClaimTypes.SubjectProvider, parts[0]),
            new Claim(IdentityClaimTypes.SubjectIssuer, "https://validated.example/"),
            new Claim(IdentityClaimTypes.Normalized, "v1")
        ], AuthenticationSchemeName);
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), AuthenticationSchemeName)));
    }
}

internal sealed class ForgedExternalAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string AuthenticationSchemeName = "Elsa.Identity.Oidc.Jwt";
    public const string Token = "forged-external";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.Authorization.ToString().Equals($"Bearer {Token}", StringComparison.Ordinal))
            return Task.FromResult(AuthenticateResult.NoResult());

        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "external-attacker"),
            new Claim(IdentityClaimTypes.TenantId, "tenant-a"),
            new Claim(IdentityClaimTypes.Permission, DefaultIdentityPermissionKeys.IdentityUsersManage)
        ], AuthenticationSchemeName);
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), AuthenticationSchemeName)));
    }
}
