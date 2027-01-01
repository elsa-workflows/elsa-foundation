using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Web;
using Elsa.Connections;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Persistence;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Secrets;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Management;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Integrations.Connectors.OAuth2.Tests;

public sealed class AuthorizeBeginApiTests
{
    [Theory]
    [InlineData("approved", 200)]
    [InlineData("cancelled", 400)]
    [InlineData("missing-code", 400)]
    public async Task The_public_browser_callback_finishes_an_authorized_start(string outcome, int expected)
    {
        using var server = new MockOAuthServer();
        await using var host = await StartHostAsync(server);
        using var client = host.GetTestClient();
        await CreateAuthorizationCodeConnectionAsync(client);
        var url = await BeginAsync(client);
        var state = HttpUtility.ParseQueryString(url.Query)["state"]!;
        Assert.True(OAuth2TokenService.TryParseState(state, out var tenantId, out var name, out var nonce));
        var suffix = outcome switch
        {
            "approved" => "&code=" + Uri.EscapeDataString(server.ApproveAuthorization(url)),
            "cancelled" => "&error=access_denied",
            _ => ""
        };
        // The provider returns a browser to Elsa's public callback without the host's test identity.
        using var response = await client.GetAsync(ConnectionsOptions.OAuthCallbackPath + "?state=" + Uri.EscapeDataString(state) + suffix);
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ISecretRecordStore>();
        var verifier = await store.FindAsync(tenantId, OAuth2SecretKeys.Pkce(name, nonce).ToLowerInvariant());
        var grant = await store.FindAsync(tenantId, OAuth2SecretKeys.Grant(name));
        var evidence = $"HTTP {(int)response.StatusCode}, provider calls {server.TokenRequestCount}, verifier {verifier?.Status.ToString() ?? "absent"}, grant {grant?.Status.ToString() ?? "absent"}";
        Assert.True((int)response.StatusCode == expected && verifier?.Status == SecretStatus.Deleted
            && (outcome == "approved" ? grant?.Status == SecretStatus.Active && server.TokenRequestCount == 1
                : grant is null && server.TokenRequestCount == 0), evidence);
        if (outcome == "approved")
        {
            using var repeated = await client.GetAsync(ConnectionsOptions.OAuthCallbackPath + "?state=" + Uri.EscapeDataString(state) + suffix);
            Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
            Assert.Equal(1, server.TokenRequestCount);
            Assert.Single((await store.FindAsync(tenantId, OAuth2SecretKeys.Grant(name)))!.Versions);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Revocation_blocks_sign_in_before_a_token_exchange_until_the_grant_is_removed(bool duringSignIn)
    {
        using var server = new MockOAuthServer();
        await using var host = await StartHostAsync(server);
        using var client = host.GetTestClient();
        await CreateAuthorizationCodeConnectionAsync(client);
        using var first = await CompleteAsync(await BeginAsync(client));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(1, server.TokenRequestCount);

        var pending = duringSignIn ? await BeginAsync(client) : null;
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ISecretRecordStore>();
        var grantName = OAuth2SecretKeys.Grant("http-oauth");
        var original = await store.FindWithRevisionAsync("tenant-a", grantName);
        Assert.NotNull(original);
        original.Secret.Revoke();
        var revoked = await store.SaveAsync(original.Secret, original.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Saved, revoked.Status);
        var connections = scope.ServiceProvider.GetRequiredService<IConnectionStore>();
        var connection = await connections.FindAsync("tenant-a", "http-oauth");
        Assert.NotNull(connection);
        Assert.Equal(ConnectionStatuses.Ready, connection.State.Status);

        if (pending is null)
        {
            using var request = Authed(HttpMethod.Post, "/connections/http-oauth/oauth/authorize");
            request.Headers.Add("X-Test-Permissions", "connections:manage");
            using var refused = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
        else
        {
            using var refused = await CompleteAsync(pending);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        Assert.Equal(1, server.TokenRequestCount);
        var retained = await store.FindWithRevisionAsync("tenant-a", grantName);
        Assert.NotNull(retained);
        Assert.Equal(SecretStatus.Revoked, retained.Secret.Status);
        Assert.Equal(revoked.Revision, retained.Revision);
        retained.Secret.Status = SecretStatus.Deleted;
        var removed = await store.SaveAsync(retained.Secret, retained.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Saved, removed.Status);
        using var recovered = await CompleteAsync(await BeginAsync(client));
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal(2, server.TokenRequestCount);

        Task<HttpResponseMessage> CompleteAsync(Uri url)
        {
            var state = HttpUtility.ParseQueryString(url.Query)["state"]!;
            var code = server.ApproveAuthorization(url);
            return client.GetAsync(ConnectionsOptions.OAuthCallbackPath + "?state=" +
                Uri.EscapeDataString(state) + "&code=" + Uri.EscapeDataString(code));
        }
    }

    [Fact]
    public async Task An_expired_start_never_contacts_the_provider_or_writes_a_grant()
    {
        using var server = new MockOAuthServer();
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        await using var host = await StartHostAsync(server, clock: clock);
        using var client = host.GetTestClient();
        await CreateAuthorizationCodeConnectionAsync(client);
        var url = await BeginAsync(client);
        var state = HttpUtility.ParseQueryString(url.Query)["state"]!;
        var code = server.ApproveAuthorization(url);
        clock.Advance(TimeSpan.FromMinutes(10));

        using var response = await client.GetAsync(ConnectionsOptions.OAuthCallbackPath + "?state=" +
            Uri.EscapeDataString(state) + "&code=" + Uri.EscapeDataString(code));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, server.TokenRequestCount);
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ISecretRecordStore>();
        Assert.Null(await store.FindAsync("tenant-a", OAuth2SecretKeys.Grant("http-oauth")));
    }

    [Theory]
    [InlineData("connections:manage", 200)]
    [InlineData("connections:manage,secrets:read", 200)]
    [InlineData("connections:manage,secrets:write", 200)]
    [InlineData("connections:test", 403)]
    [InlineData("secrets:write", 403)]
    public async Task Beginning_authorization_respects_the_declared_management_permission(string permissions, int expected)
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        await CreateAuthorizationCodeConnectionAsync(client);
        using var request = Authed(HttpMethod.Post, "/connections/http-oauth/oauth/authorize");
        request.Headers.Add("X-Test-Permissions", permissions);
        using var response = await client.SendAsync(request);
        Assert.Equal(expected, (int)response.StatusCode);
        if (!response.IsSuccessStatusCode)
            return;
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var url = new Uri(document.RootElement.GetProperty("authorizationUrl").GetString()!);
        Assert.Equal("oauth.test", url.Host);
        var query = HttpUtility.ParseQueryString(url.Query);
        Assert.False(string.IsNullOrEmpty(query["state"]));
        Assert.False(string.IsNullOrEmpty(query["code_challenge"]));
    }

    [Theory]
    [InlineData(SecretAdministration.WritePermission)]
    [InlineData(SecretAdministration.DeletePermission)]
    public async Task A_veto_on_the_grant_or_verifier_cleanup_prevents_authorization_from_starting(string veto)
    {
        using var server = new MockOAuthServer();
        await using var host = await StartHostAsync(server, veto: veto);
        await AssertSignInRefusedAsync(host, HttpStatusCode.Forbidden);
        Assert.Equal(0, server.TokenRequestCount);
    }

    [Fact]
    public async Task An_invalid_public_base_url_stops_sign_in_before_saving_a_verifier()
    {
        using var server = new MockOAuthServer();
        await using var host = await StartHostAsync(server, publicBaseUrl: "/elsa");
        await AssertSignInRefusedAsync(host, HttpStatusCode.BadRequest);
        Assert.Equal(0, server.TokenRequestCount);
    }

    private static async Task AssertSignInRefusedAsync(WebApplication host, HttpStatusCode expected)
    {
        using var client = host.GetTestClient();
        await CreateAuthorizationCodeConnectionAsync(client);
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ISecretRecordStore>();
        var before = await store.ListPageAsync("tenant-a", new SecretRecordStoreListRequest());
        using var request = Authed(HttpMethod.Post, "/connections/http-oauth/oauth/authorize");
        request.Headers.Add("X-Test-Permissions", "connections:manage");
        using var response = await client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        var after = await store.ListPageAsync("tenant-a", new SecretRecordStoreListRequest());
        Assert.Equal(before.TotalCount, after.TotalCount);
        Assert.Equal(before.Items.Select(item => item.Id), after.Items.Select(item => item.Id));
        Assert.DoesNotContain(after.Items, item => item.PendingWrite is not null);
        Assert.Null(await store.FindAsync("tenant-a", OAuth2SecretKeys.Grant("http-oauth")));
    }

    private sealed class DenyGrantOrCleanup(string veto) : IPermissionResourceHandler
    {
        public ValueTask<PermissionEvaluationResult?> EvaluateAsync(PermissionEvaluationContext context, CancellationToken cancellationToken)
        {
            var applies = context.Resource is string name && context.Permission == PermissionKey.NormalizeRequirement(veto) && (veto == SecretAdministration.WritePermission
                ? name == OAuth2SecretKeys.Grant("http-oauth")
                : name.StartsWith("connection:http-oauth:oauth2-pkce:", StringComparison.Ordinal));
            return ValueTask.FromResult<PermissionEvaluationResult?>(applies ? PermissionEvaluationResult.Denied() : null);
        }
    }

    [Fact]
    public async Task Unauthorized_request_is_refused()
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/connections/http-oauth/oauth/authorize"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Request_for_a_different_tenant_is_refused()
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        await CreateAuthorizationCodeConnectionAsync(client);

        using var response = await client.SendAsync(Authed(
            HttpMethod.Post,
            "/connections/http-oauth/oauth/authorize",
            tenantId: "tenant-b"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("https://app.example", "https://app.example/_elsa/connections/oauth/callback")]
    [InlineData("https://APP.example:443/elsa///?view=1#preview", "https://app.example/elsa/_elsa/connections/oauth/callback")]
    [InlineData("https://app.example:8443/@team/My%20App/", "https://app.example:8443/@team/My%20App/_elsa/connections/oauth/callback")]
    public async Task Setup_authorization_and_token_exchange_use_the_same_redirect_uri(string publicBaseUrl, string expected)
    {
        using var server = new MockOAuthServer();
        var pathBase = PathString.FromUriComponent(new Uri(publicBaseUrl).AbsolutePath.TrimEnd('/'));
        await using var host = await StartHostAsync(server, publicBaseUrl: publicBaseUrl, pathBase: pathBase);
        using var client = host.GetTestClient();
        await CreateAuthorizationCodeConnectionAsync(client);

        using var setup = await client.SendAsync(Authed(HttpMethod.Get, "/connections/http-oauth/oauth-redirect-uri"));
        setup.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await setup.Content.ReadAsStringAsync());
        var advertised = body.RootElement.GetProperty("redirectUri").GetString();
        Assert.Equal(expected, advertised);

        var authorization = await BeginAsync(client);
        var query = HttpUtility.ParseQueryString(authorization.Query);
        var state = query["state"];
        Assert.NotNull(state);
        Assert.True(OAuth2TokenService.TryParseState(state, out var tenantId, out var connectionName, out _));
        Assert.Equal("tenant-a", tenantId);
        Assert.Equal("http-oauth", connectionName);

        var code = server.ApproveAuthorization(authorization);
        using var callback = await client.GetAsync(
            $"{advertised}?code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(state)}");
        Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
        Assert.Equal(expected, query["redirect_uri"]);
        Assert.Equal(expected, server.LastTokenForm["redirect_uri"]);
    }

    [Fact]
    public async Task Sign_in_does_not_start_without_the_client_secret()
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        await CreateAuthorizationCodeConnectionAsync(client);
        await using var scope = host.Services.CreateAsyncScope();
        var secrets = scope.ServiceProvider.GetRequiredService<ISecretRecordStore>();
        var secret = await secrets.FindWithRevisionAsync("tenant-a", "connection:http-oauth:clientsecret");
        secret!.Secret.Status = SecretStatus.Revoked;
        await secrets.SaveAsync(secret.Secret, secret.Revision);

        using var response = await client.SendAsync(Authed(HttpMethod.Post, "/connections/http-oauth/oauth/authorize"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task<Uri> BeginAsync(HttpClient client)
    {
        using var request = Authed(HttpMethod.Post, "/connections/http-oauth/oauth/authorize");
        request.Headers.Add("X-Test-Permissions", "connections:manage");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return new Uri(document.RootElement.GetProperty("authorizationUrl").GetString()!);
    }

    private static async Task CreateAuthorizationCodeConnectionAsync(HttpClient client)
    {
        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", new
        {
            name = "http-oauth",
            typeName = "http",
            authScheme = "oauth2",
            settings = new
            {
                grantType = "authorization_code",
                tokenUrl = "https://oauth.test/token",
                authorizationUrl = "https://oauth.test/authorize",
                clientId = "valence-client",
                allowedHosts = "oauth.test",
                scopes = "read write"
            },
            secretFields = new
            {
                clientSecret = new { value = "canary-client-secret-2727" }
            }
        }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    private static HttpRequestMessage Authed(HttpMethod method, string path, object? body = null, string? tenantId = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Test-Identity", "admin");
        if (!string.IsNullOrWhiteSpace(tenantId))
            request.Headers.Add("X-Test-Tenant", tenantId);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return request;
    }

    private static async Task<WebApplication> StartHostAsync(
        MockOAuthServer? server = null,
        string? veto = null,
        TimeProvider? clock = null,
        string publicBaseUrl = "https://app.example",
        PathString pathBase = default)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Elsa:Secrets:EncryptionKey"] = "oauth2-authorize-api-tests-key",
                ["Elsa:Connections:PublicBaseUrl"] = publicBaseUrl
            })
            .Build();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IConfiguration>(configuration);
        builder.Services.AddAuthentication(HeaderAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthenticationHandler>(HeaderAuthenticationHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddFoundationIdentityAbstractions(options =>
            options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal)
            {
                HeaderAuthenticationHandler.SchemeName
            });
        builder.Services.AddHttpClient();
        builder.Services.AddSecrets(configuration);
        builder.Services.Configure<SecretsOptions>(options => options.EncryptionKey ??= "oauth2-authorize-api-tests-key");
        builder.Services.AddElsaConnections(configuration);
        builder.Services.AddOAuth2Connector();
        if (clock is not null)
            builder.Services.AddSingleton(clock);
        if (veto is not null)
            builder.Services.AddSingleton<IPermissionResourceHandler>(new DenyGrantOrCleanup(veto));
        if (server is not null)
            builder.Services.AddHttpClient(OAuth2HttpClientNames.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => server);
        new ConnectionsApiFeature().ConfigureServices(builder.Services);

        var app = builder.Build();
        if (pathBase.HasValue)
        {
            app.UsePathBase(pathBase);
            app.UseRouting();
        }
        app.UseAuthentication();
        app.UseAuthorization();
        new ConnectionsApiFeature().MapEndpoints(app, app.Environment);
        await app.StartAsync();
        return app;
    }

    private sealed class HeaderAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Identity", out var identity) || string.IsNullOrWhiteSpace(identity))
                return Task.FromResult(AuthenticateResult.NoResult());

            var tenantId = Request.Headers.TryGetValue("X-Test-Tenant", out var tenant) && !string.IsNullOrWhiteSpace(tenant)
                ? tenant.ToString()
                : "tenant-a";
            var claims = new[]
            {
                new Claim(IdentityClaimTypes.Normalized, "v1"),
                new Claim(IdentityClaimTypes.Provider, "test"),
                new Claim(IdentityClaimTypes.TenantId, tenantId)
            };
            var permissions = Request.Headers.TryGetValue("X-Test-Permissions", out var value)
                ? value.ToString().Split(',') : [PermissionKey.Wildcard];
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims.Concat(
                permissions.Select(permission => new Claim(IdentityClaimTypes.Permission, permission))), Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }

        protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }
    }
}
