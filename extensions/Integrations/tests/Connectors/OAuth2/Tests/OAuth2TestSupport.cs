using Elsa.Activities.Http.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Activities.Http.Constants;
using Elsa.Activities.Http.Options;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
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
using Microsoft.Extensions.Options;

namespace Elsa.Integrations.Connectors.OAuth2.Tests;

public enum OAuth2ClientCredentialBinding
{
    Secret,
    NamedCredential
}

internal static class OAuth2TestSupport
{
    public const string TenantId = "tenant-a";
    public const string ConnectionName = "http-oauth";
    public const string ActivityExecutionId = "actexec-oauth2";
    public const string EncryptionKey = "oauth2-connector-tests-key";
    public const string NamedCredentialName = "oauth-client";

    public static async Task<OAuth2Harness> StartAsync(
        OAuth2AuthenticationScheme scheme,
        OAuth2ClientCredentialBinding credentials = OAuth2ClientCredentialBinding.Secret,
        Action<MockOAuthServer>? configureServer = null,
        TimeProvider? timeProvider = null,
        Action<IServiceCollection>? configureServices = null,
        string? clientSecretStoreName = null,
        bool inlineClientSecret = false)
    {
        var server = new MockOAuthServer();
        configureServer?.Invoke(server);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Elsa:Secrets:EncryptionKey"] = EncryptionKey,
                ["Elsa:Connections:PublicBaseUrl"] = "https://app.example",
                [$"{NamedCredentialOptionKeys.SectionName}:{NamedCredentialName}:{NamedCredentialOptionKeys.Kind}"] = "configuration",
                [$"{NamedCredentialOptionKeys.SectionName}:{NamedCredentialName}:{NamedCredentialOptionKeys.Token}"] = server.ExpectedClientSecret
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
        services.AddSecrets(configuration);
        services.Configure<SecretsOptions>(options => options.EncryptionKey ??= EncryptionKey);
        services.AddConnections(configuration);
        services.AddConnectionsWorkflows();
        services.AddScoped<WorkflowConnectionAdmission>();
        services.AddKeyedScoped<Func<WorkflowConnectionAdmission, string?>>(typeof(WorkflowConnectionAdmission), (provider, _) =>
        {
            var admission = provider.GetRequiredService<WorkflowConnectionAdmission>();
            return current => ReferenceEquals(current, admission) ? ActivityExecutionId : null;
        });
        services.AddOAuth2Connector();
        services.AddOptions<HttpActivityOptions>();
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

        var secrets = sp.GetRequiredService<ISecretManager>();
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

        var settings = new Dictionary<string, string>(scheme.ToConnectionSettings(), StringComparer.Ordinal)
        {
            [HttpConnectionSettingKeys.AllowedHosts] = "oauth.test"
        };

        var manager = sp.GetRequiredService<IConnectionManager>();
        await manager.CreateAsync(TenantId, new CreateConnectionRequest
        {
            Name = ConnectionName,
            AuthScheme = OAuth2AuthenticationScheme.Name,
            Settings = settings,
            SecretFields = secretFields
        });

        return new OAuth2Harness(provider, scope, server, logs);
    }

    public static OAuth2AuthenticationScheme ClientCredentialsScheme(MockOAuthServer server) => new()
    {
        GrantType = OAuth2GrantTypes.ClientCredentials,
        TokenUrl = server.TokenEndpoint.ToString(),
        ScopesUrl = server.ScopesEndpoint.ToString(),
        Scopes = "read",
        ClientId = server.ExpectedClientId
    };

    public static OAuth2AuthenticationScheme AuthorizationCodeScheme(MockOAuthServer server) => new()
    {
        GrantType = OAuth2GrantTypes.AuthorizationCode,
        AuthorizationUrl = server.AuthorizationEndpoint.ToString(),
        TokenUrl = server.TokenEndpoint.ToString(),
        ScopesUrl = server.ScopesEndpoint.ToString(),
        Scopes = "read write",
        ClientId = server.ExpectedClientId
    };

    public static async Task<IActivityCompletionTransition<SendHttpRequestResult>> SendAsync(OAuth2Harness harness, Uri url)
    {
        var factory = harness.Services.GetRequiredService<IHttpClientFactory>();
        var options = harness.Services.GetRequiredService<IOptions<HttpActivityOptions>>();
        var applicator = harness.Services.GetRequiredService<IHttpConnectionApplicator>();
        var activity = new SendHttpRequest(factory, options, applicator)
        {
            Url = url,
            Method = "GET",
            Connection = new ConnectionReference(ConnectionName, ConnectionTypeNames.Http)
        };
        var context = new ActivityExecutionContext("wf-1", ActivityExecutionId, "att-1", "node-1", CancellationToken.None);
        var transition = await ((IActivity)activity).ExecuteAsync(context);
        return Assert.IsAssignableFrom<IActivityCompletionTransition<SendHttpRequestResult>>(transition);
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
    public ISecretManager Secrets => Services.GetRequiredService<ISecretManager>();
    public ISecretValueResolver SecretValues => Services.GetRequiredService<ISecretValueResolver>();

    public async ValueTask DisposeAsync()
    {
        await scope.DisposeAsync();
        await root.DisposeAsync();
        server.Dispose();
    }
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
