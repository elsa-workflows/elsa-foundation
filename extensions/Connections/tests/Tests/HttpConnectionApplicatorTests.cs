using Elsa.Activities.Runtime.Core.Models;
using Elsa.Connections.Core.Contracts;
using Elsa.Connections.Core.Exceptions;
using Elsa.Connections.Core.Models;
using Elsa.Connections.Workflows.Features;
using Elsa.Secrets.Core.Contracts;
using Elsa.Secrets.Core.Models;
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
        var secrets = scope.ServiceProvider.GetRequiredService<ISecretManager>();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();
        var applicator = scope.ServiceProvider.GetRequiredService<Elsa.Activities.Http.Connections.IHttpConnectionApplicator>();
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
        var context = new ActivityExecutionContext("wf", "actexec-1", "attempt-1", "node-1", CancellationToken.None);
        await applicator.ApplyAsync(request, new Elsa.Activities.Runtime.Core.Models.ConnectionReference("acme", "http"), context);

        Assert.Equal("Bearer tok-apply", request.Headers.GetValues("Authorization").Single());
        Assert.True(mask.HasRegistrations("actexec-1"));
        Assert.Equal("[secret:acme:token]", mask.Mask("actexec-1", "tok-apply"));
    }

    [Fact]
    public async Task Actor_applicator_refuses_other_tenants_and_unapproved_destinations_before_attaching_credentials()
    {
        await using var provider = ConnectionsTestComposition.CreateProvider(configure: services =>
            new ActorHttpConnectionsFeature().ConfigureServices(services));
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IConnectionManager>().CreateAsync(Tenant, new()
        {
            Name = "actor-partner",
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
            applicator.ApplyAsync(foreign, "actor-partner", "another-tenant", mask, "foreign", CancellationToken.None).AsTask());
        Assert.False(mask.HasRegistrations("foreign"));

        using var denied = new HttpRequestMessage(HttpMethod.Get, "https://localhost");
        await Assert.ThrowsAsync<ConnectionUnavailableException>(() =>
            applicator.ApplyAsync(denied, "actor-partner", Tenant, mask, "denied", CancellationToken.None).AsTask());
        Assert.False(mask.HasRegistrations("denied"));
        Assert.Null(denied.Headers.Authorization);

        using var overrideHost = new HttpRequestMessage(HttpMethod.Get, "https://127.0.0.1");
        overrideHost.Headers.TryAddWithoutValidation("Host", "localhost");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            applicator.ApplyAsync(overrideHost, "actor-partner", Tenant, mask, "override", CancellationToken.None).AsTask());
        Assert.False(mask.HasRegistrations("override"));
        Assert.Null(overrideHost.Headers.Authorization);
    }

    [Fact]
    public void OAuthCallback_IsTheReservedBackendPath()
    {
        Assert.Equal("/_elsa/connections/oauth/callback", Elsa.Connections.Api.ConnectionsApi.OAuthCallbackPath);
    }

    // #6396: a kernel host closes the admission for a Test Run, whose partition is still the host's tenant.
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
        var admission = new WorkflowConnectionAdmission();
        admission.Close();
        var applicator = ActivatorUtilities.CreateInstance<Elsa.Connections.Workflows.Services.HttpConnectionApplicator>(scope.ServiceProvider, admission);
        var mask = (RecordingMask)scope.ServiceProvider.GetRequiredService<IRuntimeSecretMask>();

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example/v1");
        var context = new ActivityExecutionContext("wf", "actexec-closed", "attempt-1", "node-1", CancellationToken.None);
        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() =>
            applicator.ApplyAsync(request, new ConnectionReference("acme", "http"), context).AsTask());

        Assert.Equal(ConnectionFaultCodes.Unavailable, refused.Code);
        Assert.False(request.Headers.Contains("Authorization"));
        Assert.False(mask.HasRegistrations("actexec-closed"));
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
        var applicator = scope.ServiceProvider.GetRequiredService<Elsa.Activities.Http.Connections.IHttpConnectionApplicator>();
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example/v1");
        var context = new ActivityExecutionContext("wf", "actexec-direct", "attempt-1", "node-1", CancellationToken.None);

        await applicator.ApplyAsync(request, new ConnectionReference("custom", "http"), context);

        Assert.Equal("tok-direct", request.Headers.GetValues(DirectHeaderAuthenticator.Header).Single());
        using var client = new HttpClient(new Elsa.Connections.Http.HttpConnectionRedirectHandler(new RedirectTo("https://elsewhere.example/landing")));
        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => client.SendAsync(request));
        Assert.Equal(ConnectionFaultCodes.HostNotAllowed, refused.Code);
    }

    [Fact]
    public void An_open_admission_is_the_default_and_closing_it_is_final()
    {
        var admission = new WorkflowConnectionAdmission();
        Assert.True(admission.Applies);
        admission.Close();
        Assert.False(admission.Applies);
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

        public void Register(string activityExecutionId, string referenceName, string value) =>
            _inner.Register(activityExecutionId, referenceName, value);

        public bool HasRegistrations(string activityExecutionId) => _inner.HasRegistrations(activityExecutionId);

        public string Mask(string activityExecutionId, string text) => _inner.Mask(activityExecutionId, text);

        public void Release(string activityExecutionId) => _inner.Release(activityExecutionId);
    }
}
