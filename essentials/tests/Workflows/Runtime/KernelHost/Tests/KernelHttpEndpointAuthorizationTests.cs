using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using CShells;
using Elsa.Activities.Http;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Protected HTTP Endpoints of published workflows, called over HTTP on a whole host with its own policies.</summary>
public sealed class KernelHttpEndpointAuthorizationTests
{
    private const string Clerks = "clerks";
    private static readonly PersistenceScope Scope = new(PersistenceScope.DefaultValue);

    [Fact]
    public Task Only_permitted_callers_start_and_resume_a_workflow_on_Sqlite() => CheckCallersAsync(postgres: false);

    [SkippableFact]
    public Task Only_permitted_callers_start_and_resume_a_workflow_on_PostgreSql()
    {
        PostgresTestDatabase.RequireServer();
        return CheckCallersAsync(postgres: true);
    }

    private static async Task CheckCallersAsync(bool postgres)
    {
        await using var stores = await KernelTestStores.CreateAsync(postgres, CancellationToken.None);
        await using var host = await Host.StartAsync(stores, Clerks);
        await host.PublishAsync(Workflow("order", "order",
            Endpoint("start", "orders", starts: true, Literal("Authorize", true, "Boolean")),
            Endpoint("approve", "approvals", starts: false, Literal("Policy", Clerks, "String"))));

        Assert.Equal(HttpStatusCode.Unauthorized, await host.PostAsync("orders", role: null));
        await host.StartAsync("orders", role: "guest");

        Assert.Equal(HttpStatusCode.Unauthorized, await host.PostAsync("approvals", role: null));
        Assert.Equal(HttpStatusCode.Forbidden, await host.PostAsync("approvals", role: "guest"));
        Assert.Equal(HttpStatusCode.NoContent, await host.PostAsync("approvals", role: "clerk"));
        Assert.Equal(HttpStatusCode.NotFound, await host.PostAsync("approvals", role: "clerk"));
    }

    [Fact]
    public async Task A_version_without_protection_does_not_open_the_runs_that_wait_behind_it()
    {
        await using var stores = await KernelTestStores.CreateAsync(postgres: false, CancellationToken.None);
        await using var host = await Host.StartAsync(stores, Clerks);
        WorkflowExecutable Order(string version, params RuntimeInputBinding[] protection) => Workflow("order-" + version, "order",
            Endpoint("start", "orders", starts: true), Endpoint("approve", "approvals", starts: false, protection));
        await host.PublishAsync(Order("1", Literal("Policy", Clerks, "String")));
        await host.StartAsync("orders", role: null);

        await host.PublishAsync(Order("2"));

        Assert.Equal(HttpStatusCode.NotFound, await host.PostAsync("approvals", role: null));
        await host.PublishAsync(Order("3", Literal("Policy", Clerks, "String")));
        Assert.Equal(HttpStatusCode.NoContent, await host.PostAsync("approvals", role: "clerk"));
    }

    [Fact]
    public async Task A_policy_that_the_host_does_not_have_is_refused_at_publish_and_closes_the_endpoint_when_it_disappears_later()
    {
        await using var stores = await KernelTestStores.CreateAsync(postgres: false, CancellationToken.None);
        await using (var host = await Host.StartAsync(stores, Clerks))
        {
            var refused = await host.TryPublishAsync(Workflow("typo", "typo", Endpoint("start", "typo", starts: true, Literal("Policy", "clerk", "String"))));
            Assert.False(refused.Succeeded);
            Assert.Contains("http.route.unknown-policy", refused.Diagnostic, StringComparison.Ordinal);
            Assert.Contains("'clerk'", refused.Diagnostic, StringComparison.Ordinal);

            await host.PublishAsync(Workflow("order", "order", Endpoint("start", "orders", starts: true, Literal("Policy", Clerks, "String"))));
            await host.PublishAsync(Workflow("status", "status", Endpoint("start", "status", starts: true)));
        }

        await using var restarted = await Host.StartAsync(stores, policy: "renamed");

        Assert.Equal(HttpStatusCode.InternalServerError, await restarted.PostAsync("orders", role: "clerk"));
        Assert.Equal(HttpStatusCode.Accepted, await restarted.PostAsync("status", role: null));
    }

    private static WorkflowExecutable Workflow(string artifact, string definition, params ExecutableNode[] activities) =>
        ExecutableOf(artifact, definition, Sequence("sequence", activities));

    private static ExecutableNode Endpoint(string id, string path, bool starts, params RuntimeInputBinding[] protection) => Node(id, Types.HttpEndpoint,
    [
        Literal("Path", path, "String"), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", starts, "Boolean"),
        Literal("ResponseMode", starts ? "Async" : "Sync", "String"), .. protection
    ]);

    private sealed class Host : IAsyncDisposable
    {
        private const string BasePath = "/workflows/http/";
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(60));
        private readonly WebApplication _app;
        private readonly HttpClient _client = new();

        private Host(KernelTestStores stores, string policy)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            var services = builder.Services;
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, RoleHeaderAuthentication>(nameof(RoleHeaderAuthentication), null);
            services.AddAuthorization(options => options.AddPolicy(policy, rule => rule.RequireRole("clerk")));
            services.AddSingleton(new ShellSettings { Id = new ShellId("test") });
            KernelRuntimeFixture.Add(services, stores.Provider, stores.Runtime);
            new WorkflowsRuntimeKernelHostingFeature
                { Provider = stores.Provider, SqlitePath = stores.FoundationPath, PostgresConnectionString = stores.Foundation }.ConfigureServices(services);
            var kernel = new WorkflowsRuntimeKernelFeature();
            kernel.ConfigureServices(services);
            new Elsa.Http.HttpFeature().ConfigureServices(services);
            var http = new KernelActivitiesHttpFeature();
            http.ConfigureServices(services);
            RegisterFixtureActivities(services, projectPrototypeRequests: false);
            UseRegisteredHttpActivities(services);
            services.AddSingleton<IWorkflowExecutableStartPolicy>(new AllowWorkflowExecutableStartPolicy());
            kernel.PostConfigureServices(services);
            _app = builder.Build();
            _app.UseAuthentication();
            http.MapEndpoints(_app, _app.Environment);
        }

        private KernelShellRuntime Shell => _app.Services.GetRequiredService<KernelShellRuntime>();

        internal static async Task<Host> StartAsync(KernelTestStores stores, string policy)
        {
            var host = new Host(stores, policy);
            await using (var scope = await host.OpenScopeAsync())
                await scope.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(host._deadline.Token);
            await host.Shell.PreparePublicationsAsync(host._deadline.Token);
            await new StartKernelShell(host.Shell).InitializeAsync(host._deadline.Token);
            await host._app.StartAsync(host._deadline.Token);
            host._client.BaseAddress = new(Assert.Single(host._app.Urls));
            return host;
        }

        internal async Task PublishAsync(WorkflowExecutable workflow)
        {
            var published = await TryPublishAsync(workflow);
            Assert.True(published.Succeeded, published.Diagnostic);
        }

        internal async Task<WorkflowActivationResult> TryPublishAsync(WorkflowExecutable workflow)
        {
            await using var scope = await OpenScopeAsync();
            var services = scope.ServiceProvider;
            await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(workflow, _deadline.Token);
            var (id, now) = (workflow.Identity, DateTimeOffset.UtcNow);
            var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
                id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
            var slot = await services.GetRequiredService<IWorkflowActivationAuthority>()
                .FindAsync(id.DefinitionId, KernelServing.DefaultSlotName, _deadline.Token);
            return await services.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(new(workflow, source,
                KernelServing.DefaultSlotName, "publish-" + id.ArtifactId, WorkflowActivationSource.Publishing, slot?.Revision ?? 0), _deadline.Token);
        }

        internal async Task<HttpStatusCode> PostAsync(string path, string? role)
        {
            using var response = await SendAsync(path, role);
            return response.StatusCode;
        }

        /// <summary>Starts a run with a request, and returns when the run has come to its wait.</summary>
        internal async Task StartAsync(string path, string? role)
        {
            using var response = await SendAsync(path, role);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var run = Assert.Single(response.Headers.GetValues("x-elsa-workflow-instance-id"));
            while (!await _app.Services.GetRequiredService<KernelRuns>().IsWaitingAsync(new(run), _deadline.Token))
                await Task.Delay(20, _deadline.Token);
        }

        private async Task<HttpResponseMessage> SendAsync(string path, string? role)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, BasePath + path);
            if (role is not null) request.Headers.Add(RoleHeaderAuthentication.Header, role);
            return await _client.SendAsync(request, _deadline.Token);
        }

        private ValueTask<AsyncServiceScope> OpenScopeAsync() =>
            _app.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                await _app.StopAsync(stop.Token);
                await new StopKernelShell(Shell).TerminateAsync(stop.Token);
            }
            await _app.DisposeAsync();
            _deadline.Dispose();
        }
    }

    private sealed class RoleHeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        internal const string Header = "X-Test-Role";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers[Header].ToString() is not { Length: > 0 } role) return Task.FromResult(AuthenticateResult.NoResult());
            var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new(caller, Scheme.Name)));
        }
    }
}
