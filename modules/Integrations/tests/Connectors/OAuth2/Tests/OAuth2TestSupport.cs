using System.Security.Claims;
using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Activities.Http.Sending;
using Elsa.Connections;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.NamedCredentials;
using Elsa.Connections.Core.OAuth;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Workflows;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Secrets;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Values;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Elsa.Integrations.Connectors.OAuth2.Tests;

public enum OAuth2ClientCredentialBinding
{
    Secret,
    NamedCredential
}

internal static class OAuth2TestSupport
{
    private sealed class ScopedSecretCaller(ClaimsPrincipal principal, IPermissionAuthorizationService authorization) : ISecretCaller
    {
        public string? ActorId => principal.Identity?.Name;

        public async Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, string? normalizedName, CancellationToken cancellationToken)
        {
            if (principal.Identity?.IsAuthenticated != true)
                return OperationAuthorization.AuthenticationRequired;
            if (principal.FindFirst(IdentityClaimTypes.TenantId)?.Value != tenantId)
                return OperationAuthorization.Forbidden;

            var result = await authorization.AuthorizeAsync(new PermissionEvaluationContext(principal, permission, tenantId, normalizedName), cancellationToken);
            return result.Succeeded ? OperationAuthorization.Granted : OperationAuthorization.Forbidden;
        }
    }

    public static ClaimsPrincipal Principal(string permission) =>
        new(new ClaimsIdentity(new[]
        {
            new Claim(IdentityClaimTypes.Normalized, "v1"),
            new Claim(IdentityClaimTypes.Provider, "test"),
            new Claim(IdentityClaimTypes.TenantId, TenantId),
            new Claim(IdentityClaimTypes.Permission, permission)
        }, "test"));

    public const string TenantId = "tenant-a";
    public const string ConnectionName = "http-oauth";
    public const string ActivityExecutionId = "actexec-oauth2";
    public const string EncryptionKey = "oauth2-connector-tests-key";
    public const string NamedCredentialName = "oauth-client";

    public static async Task<OAuth2Harness> StartAsync(
        IReadOnlyDictionary<string, string> scheme,
        OAuth2ClientCredentialBinding credentials = OAuth2ClientCredentialBinding.Secret,
        Action<MockOAuthServer>? configureServer = null,
        TimeProvider? timeProvider = null,
        Action<IServiceCollection>? configureServices = null,
        string? clientSecretStoreName = null,
        bool inlineClientSecret = false,
        Func<ClaimsPrincipal>? principal = null)
    {
        var server = new MockOAuthServer();
        configureServer?.Invoke(server);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Elsa:Secrets:EncryptionKey"] = EncryptionKey,
                ["Elsa:Connections:PublicBaseUrl"] = "https://app.example",
                [$"{NamedCredentialOptionKeys.SectionName}:{NamedCredentialName}:{NamedCredentialOptionKeys.Kind}"] = "configuration",
                [$"{NamedCredentialOptionKeys.SectionName}:{NamedCredentialName}:{NamedCredentialOptionKeys.Token}"] = server.ExpectedClientSecret,
                [$"{NamedCredentialOptionKeys.SectionName}:{NamedCredentialName}:{NamedCredentialOptionKeys.AllowedHosts}:0"] = server.TokenEndpoint.Host
            })
            .Build();

        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddProvider(logs);
            builder.SetMinimumLevel(LogLevel.Trace);
        });
        services.AddScoped<ISecretCaller, ScopedSecretCaller>();
        services.AddSecrets(configuration);
        services.AddFoundationIdentityAbstractions(options =>
            options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal) { "test" });
        services.AddScoped(_ => principal?.Invoke() ?? Principal(PermissionKey.Wildcard));
        services.Configure<SecretsOptions>(options => options.EncryptionKey ??= EncryptionKey);
        services.AddElsaConnections(configuration);
        services.AddConnectionsWorkflows();
        services.AddScoped<WorkflowConnectionAdmission>();
        services.AddKeyedScoped<Func<WorkflowConnectionAdmission, string?>>(typeof(WorkflowConnectionAdmission), (provider, _) =>
        {
            var admission = provider.GetRequiredService<WorkflowConnectionAdmission>();
            return current => ReferenceEquals(current, admission) ? ActivityExecutionId : null;
        });
        services.AddOAuth2Connector();
        services.AddSingleton<IWorkflowExecutionPartitionAccessor>(_ => new FixedPartition(TenantId));
        services.AddScoped<IRuntimeSecretMask, RecordingMask>();
        if (timeProvider is not null)
            services.Replace(ServiceDescriptor.Singleton(timeProvider));

        BindMockHttpClient(services, HttpActivityConstants.HttpClientName, server);
        BindMockHttpClient(services, OAuth2HttpClientNames.HttpClientName, server);
        configureServices?.Invoke(services);

        var provider = services.BuildServiceProvider();
        var scope = provider.CreateAsyncScope();
        var sp = scope.ServiceProvider;

        var secrets = sp.GetRequiredService<ISecretAdministration>();
        var secretFields = new Dictionary<string, ConnectionSecretFieldInput>();
        if (credentials == OAuth2ClientCredentialBinding.NamedCredential)
        {
            secretFields[OAuth2SecretFields.ClientSecret] = new()
            {
                SourceKind = ConnectionCredentialSourceKinds.NamedCredential,
                NamedCredentialName = NamedCredentialName
            };
        }
        else if (inlineClientSecret)
        {
            secretFields[OAuth2SecretFields.ClientSecret] = new() { Value = server.ExpectedClientSecret };
        }
        else
        {
            await secrets.CreateAsync(TenantId, new CreateSecretRequest
            {
                Name = "oauth2-client-secret",
                Value = server.ExpectedClientSecret,
                TypeName = SecretTypeNames.Text,
                StoreName = clientSecretStoreName ?? SecretStoreNames.Encrypted
            });
            secretFields[OAuth2SecretFields.ClientSecret] = new() { ExistingSecretName = "oauth2-client-secret" };
        }

        var settings = new Dictionary<string, string>(scheme, StringComparer.Ordinal)
        {
            [HttpConnectionSettingKeys.AllowedHosts] = "oauth.test"
        };

        var manager = sp.GetRequiredService<IConnectionManager>();
        await manager.CreateAsync(TenantId, new CreateConnectionRequest
        {
            Name = ConnectionName,
            AuthScheme = HttpAuthSchemes.OAuth2,
            Settings = settings,
            SecretFields = secretFields
        });

        return new OAuth2Harness(provider, scope, server, logs);
    }

    public static IReadOnlyDictionary<string, string> ClientCredentialsScheme(MockOAuthServer server) => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [OAuth2SettingKeys.GrantType] = OAuth2GrantTypes.ClientCredentials,
        [OAuth2SettingKeys.TokenUrl] = server.TokenEndpoint.ToString(),
        [OAuth2SettingKeys.ScopesUrl] = server.ScopesEndpoint.ToString(),
        [OAuth2SettingKeys.Scopes] = "read",
        [OAuth2SettingKeys.ClientId] = server.ExpectedClientId
    };

    public static IReadOnlyDictionary<string, string> AuthorizationCodeScheme(MockOAuthServer server) => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [OAuth2SettingKeys.GrantType] = OAuth2GrantTypes.AuthorizationCode,
        [OAuth2SettingKeys.AuthorizationUrl] = server.AuthorizationEndpoint.ToString(),
        [OAuth2SettingKeys.TokenUrl] = server.TokenEndpoint.ToString(),
        [OAuth2SettingKeys.ScopesUrl] = server.ScopesEndpoint.ToString(),
        [OAuth2SettingKeys.Scopes] = "read write",
        [OAuth2SettingKeys.ClientId] = server.ExpectedClientId
    };

    /// <summary>Sends a request the way a connector does: the bound connection is applied, then the named client sends it.</summary>
    public static Task<HttpResponseMessage> SendAsync(OAuth2Harness harness, Uri url, bool refreshCredentials = false) =>
        SendAsync(harness.Services, url, refreshCredentials);

    public static async Task<HttpResponseMessage> SendAsync(IServiceProvider services, Uri url, bool refreshCredentials = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (refreshCredentials)
            request.Options.Set(HttpConnectionApplyOptions.RefreshCredentials, true);
        await services.GetRequiredService<IHttpConnectionApplicator>()
            .ApplyAsync(request, new ConnectionReference(ConnectionName, ConnectionTypeNames.Http));
        return await services.GetRequiredService<IHttpClientFactory>()
            .CreateClient(HttpActivityConstants.HttpClientName).SendAsync(request);
    }

    public static ValueTask<IResolvedConnection> ResolveAsync(OAuth2Harness harness, bool allowNeedsAuthorization = false) =>
        harness.Services.GetRequiredService<IConnectionResolver>().ResolveAsync(new ConnectionResolveRequest
        {
            TenantId = TenantId,
            Name = ConnectionName,
            RequiredType = ConnectionTypeNames.Http,
            Owner = ConnectionOwners.Tenant,
            AllowNeedsAuthorization = allowNeedsAuthorization
        });

    public static async Task AuthorizeAsync(OAuth2Harness harness, MockOAuthServer server)
    {
        var tokens = harness.Services.GetRequiredService<OAuth2TokenService>();
        await using var connection = await ResolveAsync(harness, allowNeedsAuthorization: true);
        var started = await tokens.BeginAuthorizationCodeAsync(connection);
        var code = server.ApproveAuthorization(new Uri(started.AuthorizationUrl));
        var callback = harness.Services.GetRequiredService<IEnumerable<IOAuthCallbackHandler>>();
        OAuthCallbackResponse? handled = null;
        foreach (var handler in callback)
        {
            handled = await handler.TryHandleAsync(new OAuthCallbackRequest(code, started.State, null, null));
            if (handled is not null)
                break;
        }

        Assert.NotNull(handled);
        Assert.Equal(200, handled.StatusCode);
    }

    private static void BindMockHttpClient(IServiceCollection services, string name, MockOAuthServer server) =>
        services.AddHttpClient(name)
            .ConfigurePrimaryHttpMessageHandler(() => new NonDisposingHandler(server));

    private sealed class FixedPartition(string value) : IWorkflowExecutionPartitionAccessor
    {
        public WorkflowExecutionPartition Current { get; } = new(value);
    }
}

internal sealed class OAuth2Harness(
    ServiceProvider root,
    AsyncServiceScope scope,
    MockOAuthServer server,
    CapturingLoggerProvider logs) : IAsyncDisposable
{
    public IServiceProvider Services => scope.ServiceProvider;
    public MockOAuthServer Server => server;
    public CapturingLoggerProvider Logs => logs;
    public IRuntimeSecretMask Mask => Services.GetRequiredService<IRuntimeSecretMask>();
    public ISecretAdministration Secrets => Services.GetRequiredService<ISecretAdministration>();
    public ISecretValueResolver SecretValues => Services.GetRequiredService<ISecretValueResolver>();

    public async ValueTask DisposeAsync()
    {
        await scope.DisposeAsync();
        await root.DisposeAsync();
        server.Dispose();
    }
}

internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _utc = start;
    public void Advance(TimeSpan delta) => _utc += delta;
    public override DateTimeOffset GetUtcNow() => _utc;
}

internal sealed class RecordingMask : IRuntimeSecretMask
{
    private readonly DefaultRuntimeSecretMask _inner = new();
    private readonly Dictionary<string, List<(string Name, string Value)>> _values = new(StringComparer.Ordinal);

    public void Register(string activityExecutionId, string referenceName, string value)
    {
        _inner.Register(activityExecutionId, referenceName, value);
        if (!_values.TryGetValue(activityExecutionId, out var list))
            _values[activityExecutionId] = list = [];
        list.Add((referenceName, value));
    }

    public bool HasRegistrations(string activityExecutionId) => _inner.HasRegistrations(activityExecutionId);

    public IReadOnlyList<(string Name, string Value)> Registrations(string activityExecutionId) =>
        _values.GetValueOrDefault(activityExecutionId) ?? [];

    public string Mask(string activityExecutionId, string text) => _inner.Mask(activityExecutionId, text);

    public void Release(string activityExecutionId) => _inner.Release(activityExecutionId);
}

internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly List<string> _lines = [];

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines)
                return [.._lines];
        }
    }

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(_lines);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(List<string> lines) : ILogger
    {
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (lines)
                lines.Add(formatter(state, exception));
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();
        public void Dispose()
        {
        }
    }
}
