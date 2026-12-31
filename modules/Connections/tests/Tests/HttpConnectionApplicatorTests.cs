using Elsa.Activities.Http.Connections;
using Elsa.Activities;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Workflows;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Types;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Values;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Elsa.Connections.Tests;

public sealed class HttpConnectionApplicatorTests
{
    private const string Tenant = "tenant-a";

    [Fact]
    public async Task Apply_AttachesBearerAndRegistersMask()
    {
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var secrets = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();
        var applicator = scope.ServiceProvider.GetRequiredService<IHttpConnectionApplicator>();
        var mask = (RecordingMask)scope.ServiceProvider.GetRequiredService<IRuntimeSecretMask>();

        await secrets.CreateAsync(Tenant, new CreateSecretRequest
        {
            Name = "bearer-token",
            Value = "tok-apply",
            TypeName = SecretTypeNames.Text
        });
        await manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "acme",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "api.example" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = "bearer-token" }
            }
        });

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example/v1");
        await applicator.ApplyAsync(request, new ConnectionReference("acme", "http"));

        Assert.Equal("Bearer tok-apply", request.Headers.GetValues("Authorization").Single());
        Assert.True(mask.HasRegistrations("actexec-1"));
        Assert.Equal("[secret:acme:token]", mask.Mask("actexec-1", "tok-apply"));
    }

    [Fact]
    public async Task Applicator_refuses_other_tenants_and_unapproved_destinations_before_attaching_credentials()
    {
        await using var provider = ConnectionsTestComposition.CreateProvider(configure: services =>
            new HttpConnectionsFeature().ConfigureServices(services));
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IConnectionManager>().CreateAsync(Tenant, new()
        {
            Name = "partner",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "127.0.0.1" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "connection-fixture-token" }
            }
        });

        var applicator = scope.ServiceProvider.GetRequiredService<IWorkflowHttpConnectionApplier>();
        var mask = new DefaultRuntimeSecretMask();
        using var foreign = new HttpRequestMessage(HttpMethod.Get, "https://127.0.0.1");
        await Assert.ThrowsAsync<ConnectionUnavailableException>(() =>
            applicator.ApplyAsync(foreign, "partner", "another-tenant", mask, "foreign", CancellationToken.None).AsTask());
        Assert.False(mask.HasRegistrations("foreign"));

        using var denied = new HttpRequestMessage(HttpMethod.Get, "https://localhost");
        await Assert.ThrowsAsync<ConnectionUnavailableException>(() =>
            applicator.ApplyAsync(denied, "partner", Tenant, mask, "denied", CancellationToken.None).AsTask());
        Assert.False(mask.HasRegistrations("denied"));
        Assert.Null(denied.Headers.Authorization);

        using var overrideHost = new HttpRequestMessage(HttpMethod.Get, "https://127.0.0.1");
        overrideHost.Headers.TryAddWithoutValidation("Host", "localhost");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            applicator.ApplyAsync(overrideHost, "partner", Tenant, mask, "override", CancellationToken.None).AsTask());
        Assert.False(mask.HasRegistrations("override"));
        Assert.Null(overrideHost.Headers.Authorization);
    }

    [Fact]
    public void OAuthCallback_IsTheReservedBackendPath()
    {
        Assert.Equal("/_elsa/connections/oauth/callback", Elsa.Connections.ConnectionsApi.OAuthCallbackPath);
    }

    // #6396: an engine host closes the admission for a run of another tenant, whose partition is still the host's tenant.
    [Fact]
    public async Task Apply_refuses_every_connection_when_the_run_is_not_admitted_to_connections()
    {
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IConnectionManager>().CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "acme",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "api.example" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "tok-closed" }
            }
        });
        var admission = scope.ServiceProvider.GetRequiredService<WorkflowConnectionAdmission>();
        admission.Close();
        var applicator = scope.ServiceProvider.GetRequiredService<IHttpConnectionApplicator>();
        var mask = (RecordingMask)scope.ServiceProvider.GetRequiredService<IRuntimeSecretMask>();

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example/v1");
        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() =>
            applicator.ApplyAsync(request, new ConnectionReference("acme", "http")).AsTask());

        // Spec 1260: its own code, not ConnectionUnavailable, and a message that says the refusal is about the run.
        Assert.Equal(ConnectionFaultCodes.NotAdmitted, refused.Code);
        Assert.Equal("ConnectionNotAdmitted", refused.Code);
        Assert.Equal("acme", refused.ConnectionName);
        Assert.Equal(WorkflowConnectionAdmission.NotAdmittedMessage("The connection 'acme'"), refused.Message);
        Assert.Contains("The refusal is about the run, not the connection", refused.Message, StringComparison.Ordinal);
        Assert.False(((Elsa.Workflows.Runtime.Core.Contracts.IRuntimeFaultClassification)refused).IsRetryable);
        Assert.Equal(ConnectionFaultCodes.NotAdmitted, ((Elsa.Workflows.Runtime.Core.Contracts.IRuntimeFaultClassification)refused).FailureCode);
        Assert.False(request.Headers.Contains("Authorization"));
        Assert.False(mask.HasRegistrations("actexec-1"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_refuses_missing_scope_or_invocation_reader_before_resolution(bool hasAdmission)
    {
        await using var provider = ConnectionsTestComposition.CreateProvider(workflows: true, configure: services =>
        {
            services.RemoveAllKeyed<Func<WorkflowConnectionAdmission, string?>>(typeof(WorkflowConnectionAdmission));
            if (!hasAdmission)
                services.RemoveAll<WorkflowConnectionAdmission>();
            services.Replace(ServiceDescriptor.Scoped<IWorkflowExecutionPartitionAccessor>(_ => new FixedPartition(Tenant)));
            services.Replace(ServiceDescriptor.Scoped<IRuntimeSecretMask, RecordingMask>());
            services.Replace(ServiceDescriptor.Scoped<IConnectionResolver, UnexpectedResolver>());
        });
        await using var scope = provider.CreateAsyncScope();
        var applicator = scope.ServiceProvider.GetRequiredService<IHttpConnectionApplicator>();
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example/v1");

        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() =>
            applicator.ApplyAsync(request, new ConnectionReference("acme", "http")).AsTask());

        Assert.Equal(ConnectionFaultCodes.NotAdmitted, refused.Code);
        Assert.Null(request.Headers.Authorization);
    }

    private sealed class UnexpectedResolver : IConnectionResolver
    {
        public ValueTask<IResolvedConnection> ResolveAsync(ConnectionResolveRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Resolution was reached without an admitted invocation.");
    }

    // A custom authenticator that sets its credential directly records nothing itself; the applicator records it, so the
    // redirect handler keeps the request to the connection's hosts and strips the header on another origin.
    [Fact]
    public async Task What_a_custom_authenticator_applies_cannot_follow_a_redirect_the_host_policy_refuses()
    {
        await using var provider = ConnectionsTestComposition.CreateProvider(workflows: true, configure: services =>
        {
            services.Replace(ServiceDescriptor.Scoped<IWorkflowExecutionPartitionAccessor>(_ => new FixedPartition(Tenant)));
            services.Replace(ServiceDescriptor.Scoped<IRuntimeSecretMask, RecordingMask>());
            services.Insert(0, ServiceDescriptor.Singleton<IHttpRequestAuthenticator, DirectHeaderAuthenticator>());
        });
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IConnectionManager>().CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "custom",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "api.example" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "tok-direct" }
            }
        });
        var applicator = scope.ServiceProvider.GetRequiredService<IHttpConnectionApplicator>();
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example/v1");

        await applicator.ApplyAsync(request, new ConnectionReference("custom", "http"));

        Assert.Equal("tok-direct", request.Headers.GetValues(DirectHeaderAuthenticator.Header).Single());
        using var client = new HttpClient(new Elsa.Connections.Http.HttpConnectionRedirectHandler(new RedirectTo("https://elsewhere.example/landing")));
        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => client.SendAsync(request));
        Assert.Equal(ConnectionFaultCodes.HostNotAllowed, refused.Code);
    }

    // A custom authenticator that puts its credential in the query, by replacing a value already there, is held to the
    // connection's hosts as a header is.
    [Fact]
    public async Task A_query_value_a_custom_authenticator_replaces_cannot_follow_a_redirect_the_host_policy_refuses()
    {
        await using var provider = CustomAuthenticatorProvider(new QueryAuthenticator(QueryAuthenticator.ReplaceToken));
        await using var scope = provider.CreateAsyncScope();
        using var request = await ApplyCustomAsync(scope, "https://api.example/v1?token=placeholder");

        Assert.Equal("https://api.example/v1?token=tok-direct", request.RequestUri!.ToString());
        using var client = new HttpClient(new Elsa.Connections.Http.HttpConnectionRedirectHandler(new RedirectTo("https://elsewhere.example/landing?token=tok-direct")));
        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => client.SendAsync(request));
        Assert.Equal(ConnectionFaultCodes.HostNotAllowed, refused.Code);
    }

    // Otherwise a request with "?notify=true" gets an answer in which every "true" is masked.
    [Fact]
    public async Task Only_the_query_values_of_the_connection_are_secret()
    {
        await using var provider = CustomAuthenticatorProvider(new QueryAuthenticator(QueryAuthenticator.ReplaceToken));
        await using var scope = provider.CreateAsyncScope();
        using var request = await ApplyCustomAsync(scope, "https://api.example/v1?notify=true&token=placeholder");

        var mask = (RecordingMask)scope.ServiceProvider.GetRequiredService<IRuntimeSecretMask>();
        Assert.Contains("tok-direct", mask.Values);
        Assert.DoesNotContain("true", mask.Values);
    }

    // Every query value a custom authenticator adds is a credential: none of them goes on to a redirect that leaves HTTPS.
    [Fact]
    public async Task Every_query_value_a_custom_authenticator_adds_is_stripped_from_a_redirect_to_plain_http()
    {
        await using var provider = CustomAuthenticatorProvider(new QueryAuthenticator(QueryAuthenticator.AddTwo));
        await using var scope = provider.CreateAsyncScope();
        using var request = await ApplyCustomAsync(scope, "https://api.example/v1");
        var landing = new RedirectOnceThenRecord("http://api.example/landing?a=tok-direct&b=tok-direct-2");

        using var client = new HttpClient(new Elsa.Connections.Http.HttpConnectionRedirectHandler(landing));
        using var response = await client.SendAsync(request);

        Assert.Equal("http://api.example/landing", landing.Landed!.GetLeftPart(UriPartial.Path));
        Assert.DoesNotContain("tok-direct", landing.Landed.Query, StringComparison.Ordinal);
    }

    [Fact]
    public void An_open_admission_is_the_default_and_closing_it_is_final()
    {
        var admission = new WorkflowConnectionAdmission();
        Assert.True(admission.Applies);
        admission.Close();
        Assert.False(admission.Applies);
    }

    private static ServiceProvider CustomAuthenticatorProvider(IHttpRequestAuthenticator authenticator) =>
        ConnectionsTestComposition.CreateProvider(workflows: true, configure: services =>
        {
            services.Replace(ServiceDescriptor.Scoped<IWorkflowExecutionPartitionAccessor>(_ => new FixedPartition(Tenant)));
            services.Replace(ServiceDescriptor.Scoped<IRuntimeSecretMask, RecordingMask>());
            services.Insert(0, ServiceDescriptor.Singleton(authenticator));
        });

    private static async Task<HttpRequestMessage> ApplyCustomAsync(AsyncServiceScope scope, string url)
    {
        await scope.ServiceProvider.GetRequiredService<IConnectionManager>().CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "custom",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "api.example" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "tok-direct" }
            }
        });
        var applicator = scope.ServiceProvider.GetRequiredService<IHttpConnectionApplicator>();
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        await applicator.ApplyAsync(request, new ConnectionReference("custom", "http"));
        return request;
    }

    private static ServiceProvider CreateProvider() =>
        ConnectionsTestComposition.CreateProvider(workflows: true, configure: services =>
        {
            services.Replace(ServiceDescriptor.Scoped<IWorkflowExecutionPartitionAccessor>(_ => new FixedPartition(Tenant)));
            services.Replace(ServiceDescriptor.Scoped<IRuntimeSecretMask, RecordingMask>());
        });

    /// <summary>Sets the bearer token as its own header, without the built-in helpers that record what they applied.</summary>
    private sealed class DirectHeaderAuthenticator : IHttpRequestAuthenticator
    {
        public const string Header = "X-Direct-Key";
        public string SchemeName => HttpAuthSchemes.Bearer;

        public async ValueTask ApplyAsync(HttpRequestMessage request, IResolvedConnection connection, CancellationToken cancellationToken = default)
        {
            var token = await connection.GetSensitiveAsync(HttpConnectionSecretFields.Token, cancellationToken);
            request.Headers.Add(Header, token.Reveal());
        }
    }

    /// <summary>Puts the token in the query, either in place of an existing value or as two new names.</summary>
    private sealed class QueryAuthenticator(string mode) : IHttpRequestAuthenticator
    {
        public const string ReplaceToken = "replace";
        public const string AddTwo = "add-two";
        public string SchemeName => HttpAuthSchemes.Bearer;

        public async ValueTask ApplyAsync(HttpRequestMessage request, IResolvedConnection connection, CancellationToken cancellationToken = default)
        {
            var token = (await connection.GetSensitiveAsync(HttpConnectionSecretFields.Token, cancellationToken)).Reveal();
            var builder = new UriBuilder(request.RequestUri!);
            builder.Query = mode == ReplaceToken
                ? builder.Query.TrimStart('?').Replace("token=placeholder", "token=" + token, StringComparison.Ordinal)
                : $"a={token}&b={token}-2";
            request.RequestUri = builder.Uri;
        }
    }

    /// <summary>Redirects the first request to <paramref name="location"/>, then records where the next one landed.</summary>
    private sealed class RedirectOnceThenRecord(string location) : HttpMessageHandler
    {
        public Uri? Landed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Landed is null && request.RequestUri!.Scheme == Uri.UriSchemeHttps)
            {
                var redirect = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(location);
                return Task.FromResult(redirect);
            }

            Landed = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }

    /// <summary>Answers the first request with a redirect to <paramref name="location"/>.</summary>
    private sealed class RedirectTo(string location) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
            response.Headers.Location = new Uri(location);
            return Task.FromResult(response);
        }
    }

    private sealed class FixedPartition(string value) : IWorkflowExecutionPartitionAccessor
    {
        public WorkflowExecutionPartition Current { get; } = new(value);
    }

    private sealed class RecordingMask : IRuntimeSecretMask
    {
        private readonly DefaultRuntimeSecretMask _inner = new();
        public List<string> Values { get; } = [];

        public void Register(string activityExecutionId, string referenceName, string value)
        {
            Values.Add(value);
            _inner.Register(activityExecutionId, referenceName, value);
        }

        public bool HasRegistrations(string activityExecutionId) => _inner.HasRegistrations(activityExecutionId);

        public string Mask(string activityExecutionId, string text) => _inner.Mask(activityExecutionId, text);

        public void Release(string activityExecutionId) => _inner.Release(activityExecutionId);
    }
}
