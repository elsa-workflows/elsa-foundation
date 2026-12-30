using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Elsa.Api.AspNetCore;
using Elsa.Api.Capabilities.Models;
using Elsa.Foundation.Identity.Api;
using Elsa.Foundation.Identity.Api.Extensions;
using Elsa.Foundation.Identity.Api.Models;
using Elsa.Foundation.Identity.AspNetCoreIdentity;
using Elsa.Foundation.Identity.AspNetCoreIdentity.EntityFrameworkCore.DependencyInjection;
using Elsa.Foundation.Identity.AspNetCoreIdentity.Models;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Core.Iam;
using Elsa.Foundation.Identity.Core.Ownership;
using Elsa.Foundation.Identity.Core.Security;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Foundation.Identity.ExternalAuthentication;
using Elsa.Foundation.Identity.ExternalAuthentication.Api;
using Elsa.Foundation.Identity.ExternalAuthentication.Core;
using Elsa.Foundation.Identity.ExternalAuthentication.Oidc;
using Elsa.Foundation.Identity.ExternalAuthentication.Persistence.EntityFrameworkCore;
using Elsa.Foundation.Identity.OpenIddict;
using Elsa.Foundation.Identity.OpenIddict.Extensions;
using Elsa.Foundation.Identity.Persistence.EntityFrameworkCore;
using Elsa.Foundation.Identity.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Foundation.Identity.Tests.OpenIddict.VendorStore;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Types;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Elsa.Foundation.Identity.Tests.ManagedOidc;

/// <summary>The host, browser and requests the external sign-in HTTP tests share. Each class is its own xUnit collection, so they run in parallel.</summary>
public abstract class ExternalAuthenticationHttpTestBase
{
    private protected const string Management = "_elsa/identity/external-connections";

    private protected static async Task<HttpResponseMessage> ManagementPost(HttpHost host, HttpClient client, string suffix, object value)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Management + suffix) { Content = JsonContent.Create(value, value.GetType()) };
        request.Headers.Add("RequestVerificationToken", await host.Csrf(client));
        return await client.SendAsync(request);
    }

    private protected static async Task<ConnectionWriteResult> ManagementChange(HttpHost host, HttpClient client, ConnectionWrite command)
    {
        using var response = await ManagementPost(host, client, "/commands", command);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {text}");
        var result = JsonSerializer.Deserialize<ConnectionWriteResult>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.True(result.Saved);
        return result;
    }

    private protected static async Task MakeAdministrative(HttpHost host, string key)
    {
        await using var scope = host.Scope();
        var admin = (await scope.ServiceProvider.GetRequiredService<IUserStore>().FindByEmailAsync("default", TestAdmin.Email))!;
        var index = host.Options.Connections.FindIndex(record => record.Key == key);
        host.Options.Connections[index] = host.Options.Connections[index] with { Admission = new() { Type = "jit", DefaultRoleIds = admin.RoleIds.ToArray() } };
    }

    private protected static async Task<ConnectionView> View(HttpHost host, string key)
    {
        await using var scope = host.Scope();
        return Assert.Single((await scope.ServiceProvider.GetRequiredService<IConnectionRegistry>().ReadAsync()).Connections, view => view.Record.Key == key && view.Effective);
    }

    private protected sealed record SessionResponse(string Status, string? Subject, string? Provider, string[] Roles, string[] Permissions);

    private protected static async Task<SessionResponse> Session(HttpClient client) => (await client.GetFromJsonAsync<SessionResponse>("_elsa/identity/session"))!;

    private protected static async Task<AccessTokenResponse> Pair(HttpClient client)
    {
        using var response = await client.GetAsync("_elsa/identity/token");
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl!.NoStore);
        return (await response.Content.ReadFromJsonAsync<AccessTokenResponse>())!;
    }

    private protected static Task<HttpResponseMessage> Bearer(HttpClient client, string token, string path = "resource")
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    private protected sealed class HttpBrowser(HttpClientHandler handler) : HttpClient(handler)
    {
        public CookieContainer Cookies => handler.CookieContainer;
        public static HttpBrowser Create(Uri address)
        {
            var browser = new HttpBrowser(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = address };
            return browser;
        }
    }

    private protected sealed class HttpHost : IAsyncDisposable
    {
        private readonly string directory = Path.Combine(Path.GetTempPath(), $"elsa-3579-http-{Guid.NewGuid():n}");
        private WebApplication application = null!;
        public ControlledOidcServer Company { get; private set; } = null!;
        public ControlledOidcServer Partner { get; private set; } = null!;
        public SecretResolver Secrets { get; } = new();
        public RecoveryClock Clock { get; } = new();
        public Uri BaseUri { get; private set; } = null!;
        public IServiceProvider Services => application.Services;
        public ExternalAuthenticationOptions Options => Services.GetRequiredService<IOptions<ExternalAuthenticationOptions>>().Value;

        public static async Task<HttpHost> Start(Action<IServiceCollection>? configure = null, bool databaseManagement = true)
        {
            var host = new HttpHost();
            host.Company = await ControlledOidcServer.Start(host.Clock);
            host.Partner = await ControlledOidcServer.Start(host.Clock);
            Directory.CreateDirectory(host.directory);
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
            var services = builder.Services;
            services.AddSingleton<TimeProvider>(host.Clock);
            services.AddAuthorization();
            services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(host.directory, "keys"))).SetApplicationName("owned-http-fixture");
            var iam = $"Data Source={Path.Combine(host.directory, "iam.db")};Pooling=False";
            services.AddFoundationAspNetCoreIdentityEntityFrameworkCore(new() { Provider = "Sqlite", ConnectionString = iam }, TestAdmin.SeedOptions(), isDevelopmentOrDemo: true);
            if (databaseManagement) services.AddIdentityProviderConfigurationEntityFrameworkCore(new() { Provider = "Sqlite", ConnectionString = iam });
            services.AddExternalAuthenticationEntityFrameworkCore(new() { Provider = "Sqlite", ConnectionString = iam });
            services.AddSingleton<ISecretValueResolver>(host.Secrets);
            services.AddFoundationExternalOidc(options => options.AllowLoopbackHttpForDevelopment = true);
            services.AddFoundationExternalAuthentication(options =>
            {
                options.AllowDatabaseManagement = databaseManagement;
                options.Connections = [Connection("company", host.Company, true), Connection("partner", host.Partner, false)];
            });
            services.AddFoundationExternalAuthenticationApi();
            services.AddFoundationIdentityApi();
            services.Configure<Elsa.Foundation.Identity.AspNetCoreIdentity.Endpoints.LoginPageOptions>(options => { options.Layout = "field-guide"; options.Palette = "field-guide"; });
            services.AddOpenIddictVendorForTests(options => options.UseSqlite($"Data Source={Path.Combine(host.directory, "tokens.db")};Pooling=False"));
            using var signing = RSA.Create(2048);
            var signingKey = Convert.ToBase64String(signing.ExportPkcs8PrivateKey());
            services.AddFoundationIdentityOpenIddict(options => { options.IsDevelopmentOrDemo = true; options.SigningKey = signingKey; });
            services.AddAuthentication(options =>
            {
                options.DefaultScheme = OpenIddictIdentityDefaults.SelectorScheme;
                options.DefaultAuthenticateScheme = OpenIddictIdentityDefaults.SelectorScheme;
                options.DefaultChallengeScheme = OpenIddictIdentityDefaults.SelectorScheme;
            });
            configure?.Invoke(services);
            var app = host.application = builder.Build();
            app.UsePathBase("/backend");
            app.UseRouting(); app.UseAuthentication(); app.UseAuthorization();
            FoundationIdentityApi.MapFoundationIdentityApi(app);
            AspNetCoreIdentityApi.MapAspNetCoreIdentityApi(app);
            ExternalAuthenticationApi.MapExternalAuthenticationApi(app);
            app.MapGet("/resource", () => Results.Ok()).RequirePermission(DefaultIdentityPermissionKeys.IdentityUsersRead);
            app.MapGet("/admin-resource", () => Results.Ok()).RequirePermission(DefaultIdentityPermissionKeys.IdentityProvidersManage);
            await using (var scope = host.Scope())
            {
                await scope.ServiceProvider.GetRequiredService<IdentityIamDbContext>().Database.MigrateAsync();
                if (databaseManagement) await scope.ServiceProvider.GetRequiredService<IdentityProviderConfigurationDbContext>().Database.MigrateAsync();
                await scope.ServiceProvider.GetRequiredService<ExternalAuthenticationDbContext>().Database.MigrateAsync();
                await scope.ServiceProvider.GetRequiredService<OpenIddictIdentityDbContext>().Database.EnsureCreatedAsync();
            }
            await app.StartAsync();
            host.BaseUri = new(app.Urls.Single().TrimEnd('/') + "/backend/");
            host.Options.PublicBaseUrl = host.BaseUri.AbsoluteUri.TrimEnd('/');
            await using (var scope = host.Scope())
            {
                await scope.ServiceProvider.GetRequiredService<IRoleStore>().SaveAsync(new("reader", "default", "Reader", null,
                    new HashSet<string> { DefaultIdentityPermissionKeys.IdentityUsersRead }, false));
                var flows = scope.ServiceProvider.GetRequiredService<IExternalAuthenticationFlowService>();
                foreach (var (key, provider) in new[] { ("company", host.Company), ("partner", host.Partner) })
                {
                    provider.RegisteredCallbacks.Add(flows.GetCallbackUri(key, AuthenticationArtifactPurpose.SignIn)!);
                    provider.RegisteredCallbacks.Add(flows.GetCallbackUri(key, AuthenticationArtifactPurpose.Preview)!);
                }
            }
            return host;
        }

        public HttpBrowser Browser() => HttpBrowser.Create(BaseUri);
        public ServiceProvider RuntimeNode(string applicationName = "owned-http-fixture", IConnectionCatalogStore? catalog = null)
        {
            var services = new ServiceCollection();
            services.AddLogging(); services.AddSingleton(application.Environment);
            services.AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(application.Environment);
            services.AddSingleton<TimeProvider>(Clock);
            if (catalog is not null) services.AddSingleton(catalog);
            services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(directory, "keys"))).SetApplicationName(applicationName);
            var iam = $"Data Source={Path.Combine(directory, "iam.db")};Pooling=False";
            services.AddFoundationAspNetCoreIdentityEntityFrameworkCore(new() { Provider = "Sqlite", ConnectionString = iam }, isDevelopmentOrDemo: true);
            services.Configure<AspNetCoreIdentityOptions>(configured => configured.Enabled = Services.GetRequiredService<IOptions<AspNetCoreIdentityOptions>>().Value.Enabled);
            if (Options.AllowDatabaseManagement) services.AddIdentityProviderConfigurationEntityFrameworkCore(new() { Provider = "Sqlite", ConnectionString = iam });
            services.AddExternalAuthenticationEntityFrameworkCore(new() { Provider = "Sqlite", ConnectionString = iam });
            services.AddSingleton<ISecretValueResolver>(Secrets);
            services.AddFoundationExternalOidc(configured => configured.AllowLoopbackHttpForDevelopment = true);
            services.AddFoundationExternalAuthentication(configured =>
            {
                configured.PublicBaseUrl = Options.PublicBaseUrl;
                configured.AllowDatabaseManagement = Options.AllowDatabaseManagement;
                configured.AllowDeploymentOverrides = Options.AllowDeploymentOverrides;
                configured.RecoveryEvidenceLifetime = Options.RecoveryEvidenceLifetime;
                configured.Connections = Options.Connections.ToList();
            });
            services.AddFoundationExternalAuthenticationApi();
            return services.BuildServiceProvider();
        }
        public AsyncServiceScope Scope()
        {
            var scope = application.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<IPersistenceAccessContextBinder>().Bind(PersistenceAccessContext.Scoped(new PersistenceScope("default")));
            return scope;
        }
        public async Task<(int Users, int Links, int Tokens)> Counts()
        {
            await using var scope = Scope();
            var iam = scope.ServiceProvider.GetRequiredService<IdentityIamDbContext>();
            var tokens = scope.ServiceProvider.GetRequiredService<OpenIddictIdentityDbContext>();
            return (await iam.Users.CountAsync(), await iam.ExternalIdentities.CountAsync(), await tokens.Set<global::OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreToken>().CountAsync());
        }
        public async Task<string> Csrf(HttpClient browser)
        {
            using var response = await browser.GetAsync("identity/external/antiforgery");
            response.EnsureSuccessStatusCode();
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            return json.RootElement.GetProperty("requestToken").GetString()!;
        }
        public async Task<HttpResponseMessage> Begin(HttpClient browser, string key, string purpose = "signin", string? record = null, string returnUrl = "/backend/resource") =>
            await browser.PostAsync($"identity/external/{purpose}/{key}", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                [AspNetCoreIdentityDefaults.AntiforgeryFieldName] = await Csrf(browser), ["returnUrl"] = returnUrl,
                ["connectionRecordId"] = record ?? "deployment:" + key
            }));
        public async Task<Uri> StartAndAuthorize(HttpClient browser, string key = "company", string purpose = "signin", string? record = null, string returnUrl = "/backend/resource")
        {
            using var start = await Begin(browser, key, purpose, record, returnUrl);
            Assert.Equal(HttpStatusCode.Found, start.StatusCode);
            Assert.Contains(start.Headers.GetValues("Set-Cookie"), cookie => cookie.Contains("httponly", StringComparison.OrdinalIgnoreCase) && cookie.Contains("samesite=lax", StringComparison.OrdinalIgnoreCase));
            using var upstream = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            using var authorized = await upstream.GetAsync(start.Headers.Location);
            Assert.Equal(HttpStatusCode.Found, authorized.StatusCode);
            return authorized.Headers.Location!;
        }
        public async Task LoginAdministrator(HttpClient browser)
        {
            using var response = await browser.PostAsync("_elsa/identity/login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                [AspNetCoreIdentityDefaults.AntiforgeryFieldName] = await Csrf(browser), ["username"] = TestAdmin.UserName,
                ["password"] = TestAdmin.Password, ["returnUrl"] = "/backend/resource"
            }));
            Assert.Equal(HttpStatusCode.Found, response.StatusCode);
            Assert.Equal("authenticated", (await Session(browser)).Status);
        }
        private static ConnectionRecord Connection(string key, ControlledOidcServer server, bool preferred) => new()
        {
            Key = key, DisplayName = key == "company" ? "Company" : "Partner", Enabled = true, Preferred = preferred,
            Settings = new Dictionary<string, string> { ["authority"] = server.Issuer, ["clientId"] = ControlledOidcServer.ClientId },
            Secrets = new Dictionary<string, SecretReference> { ["clientSecret"] = new("client-" + key, SecretTypeNames.Text, "identity/external") },
            Admission = new() { Type = "jit", DefaultRoleIds = ["reader"] }
        };
        public async ValueTask DisposeAsync()
        {
            await application.DisposeAsync(); await Company.DisposeAsync(); await Partner.DisposeAsync(); Directory.Delete(directory, true);
        }
    }

    private protected sealed class SecretResolver : ISecretValueResolver
    {
        public int Version = 1;
        public bool Available = true;
        public ValueTask<ResolvedSecret> ResolveAsync(string tenantId, SecretReference reference, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Available ? ResolvedSecret.Success(ControlledOidcServer.ClientSecret, new()
                { Id = reference.Name, TenantId = tenantId, Name = reference.Name, Scope = reference.Scope, Status = SecretStatus.Active, CurrentVersion = Version })
                : ResolvedSecret.Failure(SecretResolutionFailureCode.NotFound, "not available"));
    }

    private protected sealed class RecoveryClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private protected static async Task<JsonElement> AccessDocument(HttpClient client, string suffix)
    {
        using var response = await client.GetAsync(Management + suffix); var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {body}");
        using var document = JsonDocument.Parse(body); return document.RootElement.Clone();
    }

    private protected static async Task GrantAdministrator(HttpHost host, params string[] permissions)
    {
        await using var scope = host.Scope();
        var admin = (await scope.ServiceProvider.GetRequiredService<IUserStore>().FindByEmailAsync("default", TestAdmin.Email))!;
        var roles = scope.ServiceProvider.GetRequiredService<IRoleStore>();
        foreach (var role in admin.RoleIds)
            await roles.SaveAsync((await roles.FindAsync("default", role))! with { Permissions = permissions.ToHashSet(StringComparer.Ordinal) });
    }

    private protected sealed class CapturedSecurityEvents : IAuditEventSink
    {
        public ConcurrentQueue<AuditEvent> Items { get; } = new();
        public bool Throw;
        public ValueTask EmitAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
        { if (Throw) throw new InvalidOperationException("notification-secret-canary"); Items.Enqueue(auditEvent); return ValueTask.CompletedTask; }
    }

    private protected static object AttachRequest(JsonElement state) => new
    {
        connectionRecordId = "deployment:company", subject = "opaque-Subject",
        expectedCatalogRevision = state.GetProperty("catalogRevision").GetString(), expectedUserRevision = state.GetProperty("userRevision").GetString()
    };

    private protected static async Task<string> SignInCompanyAndPartner(HttpHost host, HttpClient company, HttpClient partner)
    {
        var callback = await host.StartAndAuthorize(company);
        using (var returned = await company.GetAsync(callback)) Assert.Equal(HttpStatusCode.Found, returned.StatusCode);
        var user = (await Session(company)).Subject!; await LinkPartnerToSameUser(host, user);
        callback = await host.StartAndAuthorize(partner, "partner");
        using (var returned = await partner.GetAsync(callback)) Assert.Equal(HttpStatusCode.Found, returned.StatusCode);
        Assert.Equal(user, (await Session(partner)).Subject); return user;
    }

    private protected static Dictionary<string, object?> RemoveRequest(JsonElement state, string provider)
    {
        var link = state.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("provider").GetString() == provider);
        return new() { ["provider"] = provider, ["issuer"] = link.GetProperty("issuer").GetString(), ["subject"] = link.GetProperty("subject").GetString(),
            ["expectedLinkRevision"] = link.GetProperty("revision").GetString(), ["expectedUserRevision"] = state.GetProperty("userRevision").GetString(),
            ["expectedCatalogRevision"] = state.GetProperty("catalogRevision").GetString() };
    }

    private protected static async Task LinkPartnerToSameUser(HttpHost host, string user)
    {
        await using var scope = host.Scope();
        await scope.ServiceProvider.GetRequiredService<IExternalIdentityStore>().SaveAsync(new("default", "partner", "opaque-Subject", user,
            host.Clock.GetUtcNow(), host.Clock.GetUtcNow(), ExternalIdentityLinkPolicy.Admin) { Issuer = host.Partner.Issuer });
    }

    private protected static async Task RemoveAndRecreateCompanyLink(HttpHost host, string user)
    {
        await using var scope = host.Scope(); var services = scope.ServiceProvider;
        var key = new ExternalIdentityKey("default", "company", host.Company.Issuer, "opaque-Subject");
        var store = services.GetRequiredService<IRevisionAwareExternalIdentityStore>();
        var link = (await store.FindByKeyWithRevisionAsync(key))!;
        var guard = (await services.GetRequiredService<IRevisionAwareUserStore>().FindRevisionGuardAsync("default", user))!;
        Assert.Equal(ExternalIdentityRemovalStatus.Removed, (await store.RemoveWithRevisionAsync(key, guard, link.Revision)).Status);
        await services.GetRequiredService<IExternalIdentityStore>().SaveAsync(link.Record);
        var recreated = (await store.FindByKeyWithRevisionAsync(key))!;
        Assert.NotEqual(link.Revision, recreated.Revision);
        Assert.Equal(link.Record.LinkedAt, recreated.Record.LinkedAt);
    }

    private protected static async Task AddLinkTarget(HttpHost host, string id)
    {
        await using var scope = host.Scope();
        await scope.ServiceProvider.GetRequiredService<IUserStore>().SaveAsync(new(id, "default", id, null, id,
            UserStatus.Active, ResourceOwnership.Foundation, new HashSet<string> { "reader" }, new HashSet<string>()));
    }
}
