using System.Security.Claims;
using System.Text;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Encryption;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Elsa.Secrets.Tests.Support;

/// <summary>Hosts the mapped Secrets endpoints with real authorization and a deterministic test identity.</summary>
public sealed class SecretsCanaryHost : IAsyncDisposable
{
    public const string IdentityHeader = "X-Secrets-Canary-Identity";
    public const string AlphaTenant = "tenant-alpha";
    public const string BetaTenant = "tenant-beta";
    public const string ActiveName = "shared.name";
    public const string SensitiveMarker = "secrets-1348-sensitive-marker";
    public const string ConfigurationKey = "Canary:Secrets:Shared";
    public const string ConfigurationValue = "secrets-1348-configuration-value";
    public static DateTimeOffset FixedUtcNow { get; } = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly IHost _host;

    private SecretsCanaryHost(IHost host, IReadOnlyList<EndpointDataSource> endpointDataSources)
    {
        _host = host;
        Client = host.GetTestClient();
        EndpointDataSources = endpointDataSources;
    }

    public HttpClient Client { get; }

    public IServiceProvider Services => _host.Services;

    public IReadOnlyList<EndpointDataSource> EndpointDataSources { get; }

    internal Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? identity, string? json = null) =>
        SendAsync(method, path, identity, json is null ? null : new StringContent(json, Encoding.UTF8, "application/json"));

    internal async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? identity, HttpContent? content)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (identity is not null)
            request.Headers.TryAddWithoutValidation(IdentityHeader, identity);
        return await Client.SendAsync(request);
    }

    public static async Task<SecretsCanaryHost> StartMigratedAsync(Action<IServiceCollection>? configureServices = null)
    {
        IReadOnlyList<EndpointDataSource>? endpointDataSources = null;
        var host = new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.UseSetting(WebHostDefaults.EnvironmentKey, Environments.Development);
                webHost.ConfigureServices(services =>
                {
                    services.AddLogging();
                    services.AddRouting();
                    services.AddAuthentication(CanaryAuthenticationHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, CanaryAuthenticationHandler>(
                            CanaryAuthenticationHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddOpenApi();
                    services.AddSingleton<IConfiguration>(Configuration());
                    services.Configure<SecretsOptions>(options =>
                        options.EncryptionKey = "secrets-canary-encryption-key");
                    services.AddFoundationIdentityAbstractions(options =>
                        options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal)
                        {
                            CanaryAuthenticationHandler.SchemeName
                        });
                    services.AddSingleton<TimeProvider>(new FakeTimeProvider(FixedUtcNow));
                    services.AddScoped<IPermissionResourceHandler, CanaryPermissionResourceHandler>();

                    configureServices?.Invoke(services);
                    new SecretsApiFeature().ConfigureServices(services);
                });
                webHost.Configure(app =>
                {
                    app.Use(async (context, next) =>
                    {
                        context.TraceIdentifier = "secrets-canary-trace";
                        await next(context);
                    });
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints =>
                    {
                        SecretsApi.MapSecretsApi(endpoints);
                        endpoints.MapOpenApi();
                        endpointDataSources = endpoints.DataSources.ToArray();
                    });
                });
            })
            .Build();

        await host.StartAsync();
        await SeedAsync(host.Services);
        return new SecretsCanaryHost(host, endpointDataSources ?? []);
    }

    public async Task<string> GetCurrentOpenApiDocumentAsync()
    {
        using var response = await Client.GetAsync("/openapi/v1.json");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
    }

    private static IConfiguration Configuration() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Elsa:Secrets:EncryptionKey"] = "secrets-canary-encryption-key",
            [ConfigurationKey] = ConfigurationValue
        })
        .Build();

    private static async Task SeedAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var recordStore = scope.ServiceProvider.GetRequiredService<ISecretRecordStore>();
        var protector = scope.ServiceProvider.GetRequiredService<ISecretValueProtector>();

        await recordStore.TryAddAsync(Encrypted(
            AlphaTenant, ActiveName, "secret-alpha-shared", "Alpha shared", protector.Protect(SensitiveMarker)));
        await recordStore.TryAddAsync(Encrypted(
            BetaTenant, ActiveName, "secret-beta-shared", "Beta shared", protector.Protect("beta-private-value")));
        await recordStore.TryAddAsync(ConfigurationBacked(
            AlphaTenant, "configuration.secret", "secret-alpha-configuration"));
        await recordStore.TryAddAsync(Encrypted(
            AlphaTenant, "revoked.secret", "secret-alpha-revoked", "Revoked", protector.Protect("revoked-value"), SecretStatus.Revoked));
        await recordStore.TryAddAsync(Encrypted(
            AlphaTenant, "deleted.secret", "secret-alpha-deleted", "Deleted", protector.Protect("deleted-value"), SecretStatus.Deleted));
        await recordStore.TryAddAsync(Expired(
            AlphaTenant, "expired.secret", "secret-alpha-expired", protector.Protect("expired-value")));
    }

    private static Secret Encrypted(
        string tenantId,
        string name,
        string id,
        string displayName,
        string protectedValue,
        SecretStatus status = SecretStatus.Active) =>
        new()
        {
            Id = id,
            TenantId = tenantId,
            Name = name,
            DisplayName = displayName,
            Description = $"{displayName} description",
            TypeName = SecretTypeNames.Text,
            StoreName = SecretStoreNames.Encrypted,
            Scope = "workflow",
            Tags = new HashSet<string>(["canary", tenantId], StringComparer.OrdinalIgnoreCase),
            Status = status,
            CreatedAt = FixedUtcNow.AddMinutes(-5),
            Versions =
            [
                new SecretVersion
                {
                    Version = 1,
                    Status = status is SecretStatus.Revoked or SecretStatus.Deleted ? status : SecretStatus.Active,
                    CreatedAt = FixedUtcNow.AddMinutes(-5),
                    Payload = new SecretPayload
                    {
                        Metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["protectedValue"] = protectedValue
                        }
                    }
                }
            ]
        };

    private static Secret ConfigurationBacked(string tenantId, string name, string id) => new()
    {
        Id = id,
        TenantId = tenantId,
        Name = name,
        DisplayName = "Configuration secret",
        Description = "Configuration-backed canary secret",
        TypeName = SecretTypeNames.Text,
        StoreName = SecretStoreNames.Configuration,
        Scope = "application",
        Tags = new HashSet<string>(["canary", "configuration"], StringComparer.OrdinalIgnoreCase),
        Status = SecretStatus.Active,
        CreatedAt = FixedUtcNow.AddMinutes(-5),
        Versions =
        [
            new SecretVersion
            {
                Version = 1,
                CreatedAt = FixedUtcNow.AddMinutes(-5),
                Payload = new SecretPayload
                {
                    Metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["configurationKey"] = ConfigurationKey
                    }
                }
            }
        ]
    };

    private static Secret Expired(string tenantId, string name, string id, string protectedValue)
    {
        var secret = Encrypted(tenantId, name, id, "Expired", protectedValue);
        secret.Versions[0].ExpiresAt = FixedUtcNow.AddMinutes(-1);
        return secret;
    }

    private sealed class CanaryPermissionResourceHandler(IHttpContextAccessor accessor) : IPermissionResourceHandler
    {
        // The canary can refuse a whole request, never specific names within a list.
        public bool MayRestrictIndividualResources(string permission) => false;

        public ValueTask<PermissionEvaluationResult?> EvaluateAsync(
            PermissionEvaluationContext context,
            CancellationToken cancellationToken = default)
        {
            var request = (context.Resource as HttpContext) ?? accessor.HttpContext;
            return ValueTask.FromResult<PermissionEvaluationResult?>(
                request?.Request.Headers[IdentityHeader].ToString().Contains("resource-denied", StringComparison.Ordinal)
                    == true
                    ? PermissionEvaluationResult.Denied("The canary resource denied the request.")
                    : null);
        }
    }

    private sealed class CanaryAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "secrets-canary";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(IdentityHeader, out var values))
                return Task.FromResult(AuthenticateResult.NoResult());

            var fixture = values.ToString();
            var parts = fixture.Split('|', StringSplitOptions.TrimEntries);
            var permission = parts.ElementAtOrDefault(0);
            var tenant = parts.ElementAtOrDefault(1);
            var claims = new List<Claim>
            {
                new(IdentityClaimTypes.Normalized, permission == "untrusted" ? "legacy" : "v1"),
                new(IdentityClaimTypes.Provider, "secrets-canary")
            };

            if (!string.Equals(tenant, "no-tenant", StringComparison.Ordinal))
                claims.Add(new Claim(IdentityClaimTypes.TenantId, tenant is "tenant-beta" ? BetaTenant : AlphaTenant));

            var permissionValue = permission switch
            {
                "read" or "untrusted" or "two-readers" or "resource-denied" => "secrets:read",
                "write" => "secrets:write",
                "update-value" => "secrets:update-value",
                "delete" => "secrets:delete",
                "test" => "secrets:test",
                "wildcard" => PermissionKey.Wildcard,
                _ => null
            };
            if (permissionValue is not null)
                claims.Add(new Claim(IdentityClaimTypes.Permission, permissionValue));

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
            if (permission == "two-readers")
                principal.AddIdentity(new ClaimsIdentity(claims, SchemeName));

            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
        }
    }
}
