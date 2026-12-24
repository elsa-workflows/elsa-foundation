using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.ActorFoundation.Hosting;
using Elsa.Activities.Http.Connections;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Connections.Core.Contracts;
using Elsa.Connections.Core.Exceptions;
using Elsa.Connections.Core.Models;
using Elsa.Connections.Extensions;
using Elsa.Connections.Workflows.Features;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Secrets.Extensions;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Kernel.Foundation.Hosting;
using Kernel.Native;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using ActivityExecutionContext = Elsa.Activities.Runtime.Core.Models.ActivityExecutionContext;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// #6396: an installed activity with a connection input, as a connector activity is built, runs on a kernel shell with the
/// tenant's stored connection applied, and what the connection reveals stays out of what the run keeps.
/// </summary>
public sealed class KernelShellInstalledConnectionTests
{
    private const string Alias = "Tests.ConnectorPing";
    private const string Token = "fixture-connector-token";

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task An_installed_activity_applies_its_tenants_connection_and_keeps_its_credential_out_of_the_run(bool rejects, bool redirects)
    {
        const string workflowPath = "installed-connector";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        // With redirects, the connection puts an api-key in a custom header, which a client's own redirect following keeps;
        // the first origin answers with a redirect to a second origin (another port), which must not receive it.
        const string keyHeader = "x-partner-key";
        var calls = new ConcurrentQueue<string>();
        var landed = new ConcurrentQueue<string>();
        var receiverBuilder = WebApplication.CreateSlimBuilder();
        receiverBuilder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, 0);
            kestrel.Listen(IPAddress.Loopback, 0);
        });
        receiverBuilder.Logging.ClearProviders();
        await using var receiver = receiverBuilder.Build();
        receiver.MapGet("/ping", (HttpContext context) =>
        {
            calls.Enqueue(redirects ? context.Request.Headers[keyHeader].ToString() : context.Request.Headers.Authorization.ToString());
            if (redirects)
                return Results.Redirect(receiver.Urls.Last() + "/landing");
            return rejects ? Results.StatusCode(401) : Results.NoContent();
        });
        receiver.MapGet("/landing", (HttpContext context) =>
        {
            landed.Enqueue(context.Request.Headers[keyHeader].ToString());
            return Results.NoContent();
        });
        await receiver.StartAsync(token);

        var directory = Directory.CreateTempSubdirectory("kernel-installed-connection");
        try
        {
            var tenant = new PersistenceScope(PersistenceScope.DefaultValue);
            var scope = EmbeddedTenant.Bind(tenant.Value);
            await using var host = BuildHost(directory);
            await using (var setup = await host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(tenant))
            {
                await setup.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
                var settings = new Dictionary<string, string>
                {
                    [HttpConnectionSettingKeys.AllowedHosts] = IPAddress.Loopback.ToString(),
                    [HttpConnectionSettingKeys.AllowInsecureHttp] = "true"
                };
                if (redirects)
                {
                    settings[HttpConnectionSettingKeys.ApiKeyPlacement] = ApiKeyPlacements.Header;
                    settings[HttpConnectionSettingKeys.ApiKeyHeaderName] = keyHeader;
                }
                await setup.ServiceProvider.GetRequiredService<IConnectionManager>().CreateAsync(tenant.Value, new()
                {
                    Name = "partner",
                    AuthScheme = redirects ? HttpAuthSchemes.ApiKey : HttpAuthSchemes.Bearer,
                    Settings = settings,
                    SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
                    {
                        [redirects ? HttpConnectionSecretFields.ApiKey : HttpConnectionSecretFields.Token] =
                            new() { Value = redirects ? Token : "Bearer " + Token }
                    }
                }, token);
            }

            var shell = host.GetRequiredService<KernelShellRuntime>();
            await shell.StartAsync(token);
            try
            {
                var serving = host.GetRequiredService<KernelServing>();
                await using var catalog = await host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(tenant);
                var registration = new LegacyActivitySource([new(typeof(ConnectorPing))], catalog.ServiceProvider).Activities().Single();
                var ping = new Node("ping", typeof(RegisteredLeaf))
                {
                    Hosted = new HostedActivityRef(Alias, External: true)
                    {
                        Outcomes = ["Done"],
                        PinnedVersion = registration.Descriptor.Version,
                        ActivationRegistration = registration
                    }
                };
                ping.Inputs["connection"] = Binding.Literal(new JsonObject { ["connection"] = "partner", ["type"] = "http" });
                ping.Inputs["url"] = Binding.Literal(receiver.Urls.First() + "/ping");
                await serving.ServeHostWorkflowAsync(Wf.Workflow("installed-connector", TestWf.Flowchart("steps",
                    [PrototypeHttp.HttpEndpoint("start", workflowPath), ping, PrototypeHttp.Respond("answer", Binding.Result("ping"), contentType: "application/json")],
                    [new Connection("start", "ping", "Done"), new Connection("ping", "answer", "Done")])), token);
                var handler = new KernelHttpRequestHandler(serving, shell.IngressAsync,
                    host.GetRequiredService<KernelShellStorage>().ReadClockAsync, scope, "/workflows/http",
                    TimeSpan.FromSeconds(10), maxRequestBodyBytes: 4096, enforceRequestTimeout: true);

                await using var response = new MemoryStream();
                var context = new DefaultHttpContext { RequestAborted = token };
                var path = "/workflows/http/" + workflowPath;
                context.Request.Path = path;
                context.Request.Method = "POST";
                context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget = path;
                context.Response.Body = response;
                await handler.HandleAsync(context);

                Assert.Equal(redirects ? Token : "Bearer " + Token, Assert.Single(calls));
                if (redirects) Assert.Equal("", Assert.Single(landed));
                if (rejects) Assert.Equal(500, context.Response.StatusCode);
                else Assert.Equal(204, JsonSerializer.Deserialize<int>(response.ToArray()));
                var actor = new Kernel.Foundation.Contracts.ActorRef(Assert.Single(context.Response.Headers[KernelHttpEdge.WorkflowInstanceIdHeader])!);
                var reads = await shell.ReadAsync(token);
                var view = await reads.GetAsync(scope, actor, token);
                Assert.Equal(rejects ? Kernel.Foundation.Contracts.ActorStatus.Faulted : Kernel.Foundation.Contracts.ActorStatus.Finished, view!.Header.Status);
                // The run's journal and header keep nothing the connection revealed. The fault message itself is masked by the
                // host (InstalledActivityTests covers that); here it must not carry the credential into what the run keeps.
                var persisted = JsonSerializer.Serialize(await reads.TailAsync(scope, actor, cancellationToken: token)) + JsonSerializer.Serialize(view);
                Assert.DoesNotContain(Token, persisted);
            }
            finally
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await shell.StopAsync(stop.Token);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Connection_admission_is_isolated_across_overlapping_invocations_and_lives_through_disposal()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var directory = Directory.CreateTempSubdirectory("kernel-installed-connection-scope");
        try
        {
            await using var host = BuildHost(directory, services => services.AddScoped<InvocationProbe>());
            var tenant = new PersistenceScope(PersistenceScope.DefaultValue);
            var scopes = host.GetRequiredService<IServiceScopeFactory>();
            await using (var setup = await scopes.CreateAsyncScopeAsync(tenant))
            {
                await setup.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
                await setup.ServiceProvider.GetRequiredService<IConnectionManager>().CreateAsync(tenant.Value, new()
                {
                    Name = "partner",
                    AuthScheme = HttpAuthSchemes.Bearer,
                    Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "api.example" },
                    SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
                    {
                        [HttpConnectionSecretFields.Token] = new() { Value = Token }
                    }
                }, token);
            }

            var runner = host.GetRequiredService<RegisteredLeafInvocation>();
            await using var outer = await scopes.CreateAsyncScopeAsync(tenant);
            await using var inner = await scopes.CreateAsyncScopeAsync(tenant);
            var a = outer.ServiceProvider.GetRequiredService<InvocationProbe>();
            var b = inner.ServiceProvider.GetRequiredService<InvocationProbe>();
            Assert.Null(a.InvocationId);
            Assert.Null(b.InvocationId);
            var absent = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => a.ApplyAsync(token));
            Assert.Equal(WorkflowConnectionAdmission.NotAdmittedCode, absent.Code);
            a.Hold = true;
            b.ThrowOnDispose = true;

            var outerRun = runner.RunInScopeAsync(outer, ProbeCall("1/0"), token, appliesConnections: true).AsTask();
            try
            {
                await a.Entered.Task.WaitAsync(token);
                Assert.Equal("ping@1/0", a.InvocationId);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    runner.RunAsync(outer.ServiceProvider, ProbeCall("1/1"), token).AsTask());
                Assert.Equal("ping@1/0", a.InvocationId);
                Assert.Null(a.ReadInvocation(b.Admission));

                var result = await runner.RunInScopeAsync(inner, ProbeCall("1/1"), token, appliesConnections: true);
                Assert.Equal(TransitionKind.Fault, result.Kind);
                Assert.DoesNotContain(Token, result.Fault!.Message, StringComparison.Ordinal);
                Assert.Contains("[secret:partner:authorization]", result.Fault.Message, StringComparison.Ordinal);
                Assert.Equal("ping@1/1", b.AtDisposal);
                Assert.Null(b.InvocationId);
                Assert.True(a.Mask.HasRegistrations("ping@1/0"));
                Assert.False(a.Mask.HasRegistrations("ping@1/1"));
                Assert.Equal("ping@1/0", a.InvocationId);
            }
            finally
            {
                a.Release.TrySetResult();
                await outerRun;
            }

            Assert.Equal(TransitionKind.Complete, (await outerRun).Kind);
            Assert.Equal("ping@1/0", a.AtDisposal);
            Assert.Null(a.InvocationId);
            await Assert.ThrowsAsync<ConnectionUnavailableException>(() => a.ApplyAsync(token));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static NativeHostedCall ProbeCall(string iterationPath) =>
        new(Alias, [], "instance", "frame", "ping", 0, "effect", iterationPath)
        {
            CreateActivity = services => ActivatorUtilities.CreateInstance<InvocationProbeActivity>(services)
        };

    private static ServiceProvider BuildHost(DirectoryInfo directory, Action<IServiceCollection>? configure = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Elsa:Secrets:EncryptionKey"] = "kernel-installed-connection-testing-key"
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddSecrets(config);
        services.AddConnections(config);
        new Elsa.Activities.Http.KernelActivitiesHttpFeature().ConfigureServices(services);
        new ActorHttpConnectionsFeature().ConfigureServices(services);
        var runtime = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory.FullName, "runtime.db"), Pooling = false
        }.ToString();
        KernelRuntimeFixture.Add(services, "Sqlite", runtime);
        var hosting = new WorkflowsRuntimeKernelHostingFeature
        {
            Provider = "Sqlite", SqlitePath = Path.Combine(directory.FullName, "foundation.db")
        };
        hosting.ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        Compiled.RegisterFixtureActivities(services);
        new WorkflowsRuntimeKernelFeature().PostConfigureServices(services);
        hosting.PostConfigureServices(services);
        configure?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    public sealed class InvocationProbe(
        IHttpConnectionApplicator applicator,
        IRuntimeSecretMask mask,
        WorkflowConnectionAdmission admission,
        [FromKeyedServices(typeof(WorkflowConnectionAdmission))] Func<WorkflowConnectionAdmission, string?> readInvocation)
        : IAsyncDisposable
    {
        public IRuntimeSecretMask Mask => mask;
        public WorkflowConnectionAdmission Admission => admission;
        public Func<WorkflowConnectionAdmission, string?> ReadInvocation => readInvocation;
        public string? InvocationId => readInvocation(admission);
        public string? AtDisposal { get; private set; }
        public string? Authorization { get; private set; }
        public bool Hold { get; set; }
        public bool ThrowOnDispose { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task ApplyAsync(CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example/ping");
            await applicator.ApplyAsync(request, new ConnectionReference("partner", "http"), cancellationToken);
            Authorization = request.Headers.Authorization?.ToString();
            Assert.Equal("Bearer " + Token, Authorization);
        }

        public ValueTask DisposeAsync()
        {
            AtDisposal = InvocationId;
            if (ThrowOnDispose)
                throw new HttpRequestException($"Disposal failed after applying {Authorization}.");
            return ValueTask.CompletedTask;
        }
    }

    public sealed class InvocationProbeActivity(InvocationProbe probe) : Elsa.Activities.Runtime.Core.Models.Activity<int>
    {
        protected override async ValueTask<Elsa.Activities.Runtime.Core.Models.ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context)
        {
            try
            {
                await probe.ApplyAsync(context.CancellationToken);
                Assert.True(probe.Mask.HasRegistrations(context.InvocationId));
                probe.Entered.SetResult();
            }
            catch (Exception error)
            {
                probe.Entered.TrySetException(error);
                throw;
            }

            if (probe.Hold)
                await probe.Release.Task.WaitAsync(context.CancellationToken);
            return Elsa.Activities.Runtime.Core.Models.ActivityTransition.Complete(204);
        }
    }

    /// <summary>A connector activity: it applies its bound connection to a request and answers the status code.</summary>
    [Activity(Alias)]
    [Version("1.0.0")]
    public sealed class ConnectorPing(IHttpConnectionApplicator connections, IHttpClientFactory clients) : Elsa.Activities.Runtime.Core.Models.Activity<int>
    {
        [ActivityInput(Key = "connection")]
        [ActivityConnection(ConnectionType = "http")]
        public ConnectionReference? Connection { get; set; }

        [ActivityInput(Key = "url")]
        public string Url { get; set; } = "";

        protected override async ValueTask<Elsa.Activities.Runtime.Core.Models.ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Url);
            await connections.ApplyAsync(request, Connection, context.CancellationToken);
            // The named client a connector activity creates, as the Integrations SDK's ConnectorActivity does.
            using var client = clients.CreateClient(Elsa.Activities.Http.Constants.HttpActivityConstants.HttpClientName);
            using var response = await client.SendAsync(request, context.CancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"The partner refused {request.Headers.Authorization} with {(int)response.StatusCode}.");
            return Elsa.Activities.Runtime.Core.Models.ActivityTransition.Complete((int)response.StatusCode);
        }
    }
}
