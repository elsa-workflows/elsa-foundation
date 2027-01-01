using Elsa.Actors.Hosting;
using Elsa.Workflows.Engine.Serving;
using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Activities.Http.Connections;
using Elsa.Connections;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Workflows;
using Elsa.Integrations.Connectors.Microsoft365;
using Elsa.Integrations.Connectors.Slack;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Secrets;
using Elsa.Secrets.Core.Management;
using Elsa.Testing;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Model;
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
using ConnectionReference = Elsa.Activities.ConnectionReference;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// #6396: an installed activity with a connection input, as a connector activity is built, runs on an engine shell with the
/// tenant's stored connection applied, and what the connection reveals stays out of what the run keeps.
/// </summary>
public sealed class EngineShellInstalledConnectionTests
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

        var directory = Directory.CreateTempSubdirectory("engine-installed-connection");
        try
        {
            var tenant = new PersistenceScope(PersistenceScope.DefaultValue);
            var scope = EmbeddedActorTenant.Bind(tenant.Value);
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
                var manager = ConnectionSetupCaller.ForTenant(setup.ServiceProvider, tenant.Value);
                await manager.CreateAsync(tenant.Value, new()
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

            var shell = host.GetRequiredService<EngineShellRuntime>();
            await shell.StartAsync(token);
            try
            {
                await using var publishing = await host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(tenant);
                await ShellHttp.PublishAsync(publishing.ServiceProvider, Compiled.ExecutableOf("installed-connector@1", "installed-connector", Compiled.Flowchart("steps",
                    [
                        Compiled.Node("start", Compiled.Types.HttpEndpoint, [Compiled.Literal("Path", workflowPath), Compiled.Literal("SupportedMethods", new[] { "POST" }),
                            Compiled.Literal("CanStartWorkflow", true, "Boolean")]),
                        Compiled.Node("ping", Alias, [Compiled.Literal("connection", new { connection = "partner", type = "http" }),
                            Compiled.Literal("url", receiver.Urls.First() + "/ping", "String")], descriptorType: Elsa.Activities.ActivityRegistry.CatalogConsumer),
                        Compiled.Node("answer", Compiled.Types.WriteHttpResponse, [Compiled.Result("Body", "ping", "$result"), Compiled.Literal("ContentType", "application/json")])
                    ],
                    ("start", "Done", "ping"), ("ping", "Done", "answer"))), token);

                var response = await ShellHttp.PostAsync(host, workflowPath, token);

                Assert.Equal(redirects ? Token : "Bearer " + Token, Assert.Single(calls));
                if (redirects) Assert.Equal("", Assert.Single(landed));
                if (rejects) Assert.Equal(500, response.StatusCode);
                else Assert.Equal(204, JsonSerializer.Deserialize<int>(response.Body));
                var actor = new Elsa.Actors.Core.ActorRef(Assert.Single(response.Headers[ShippedHttp.WorkflowInstanceIdHeader])!);
                var reads = await shell.ReadAsync(token);
                var view = await reads.GetAsync(scope, actor, token);
                Assert.Equal(rejects ? Elsa.Actors.Core.ActorStatus.Faulted : Elsa.Actors.Core.ActorStatus.Finished, view!.Header.Status);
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

    public static TheoryData<string, string, Dictionary<string, string>> Sends => new()
    {
        { "Microsoft365.SendMail", "graph.microsoft.com", new() { ["To"] = "ada@example.com", ["Subject"] = "Hello", ["Body"] = "World" } },
        { "Microsoft365.PostTeamsChannelMessage", "graph.microsoft.com", new() { ["TeamId"] = "team", ["ChannelId"] = "channel", ["Content"] = "Hello" } },
        { "Slack.SendMessage", "slack.com", new() { ["Channel"] = "C1", ["Text"] = "Hello" } },
        { "Slack.ReplyInThread", "slack.com", new() { ["Channel"] = "C1", ["ThreadTs"] = "1.2", ["Text"] = "Hello" } }
    };

    [Theory]
    [MemberData(nameof(Sends))]
    public async Task A_connector_sends_a_message_as_a_background_job_with_its_tenants_connection(string activity, string service, Dictionary<string, string> inputs)
    {
        var (answer, calls) = await SendMessageAsync(activity, service, inputs, loseAnswer: false);

        Assert.Equal("sent", answer);
        Assert.Equal((service, "Bearer " + Token, 1L), Assert.Single(calls));
    }

    [Theory]
    [MemberData(nameof(Sends))]
    public async Task A_workflow_goes_on_from_Unknown_when_the_answer_to_its_message_is_lost(string activity, string service, Dictionary<string, string> inputs)
    {
        var (answer, calls) = await SendMessageAsync(activity, service, new(inputs) { ["IfUncertain"] = "ContinueAsUnknown" }, loseAnswer: true);

        Assert.Equal("unknown", answer);
        Assert.Single(calls);
    }

    private static async Task<(string Answer, IReadOnlyCollection<(string Host, string Authorization, long RunningJobs)> Calls)> SendMessageAsync(
        string activity, string service, Dictionary<string, string> inputs, bool loseAnswer)
    {
        const string workflowPath = "send-message";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var directory = Directory.CreateTempSubdirectory("engine-connector-send");
        try
        {
            var tenant = new PersistenceScope(PersistenceScope.DefaultValue);
            var partner = new MessageService(Path.Combine(directory.FullName, "foundation.db"), loseAnswer);
            await using var host = BuildHost(directory, services =>
            {
                services.AddMicrosoft365Connector();
                services.AddSlackConnector();
                services.AddHttpClient(Elsa.Activities.Http.Sending.HttpActivityConstants.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => partner);
            });
            await using (var setup = await host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(tenant))
            {
                await setup.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
                var manager = ConnectionSetupCaller.ForTenant(setup.ServiceProvider, tenant.Value);
                await manager.CreateAsync(tenant.Value, new()
                {
                    Name = "partner",
                    AuthScheme = HttpAuthSchemes.Bearer,
                    Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = service },
                    SecretFields = new Dictionary<string, ConnectionSecretFieldInput> { [HttpConnectionSecretFields.Token] = new() { Value = Token } }
                }, token);
            }

            var shell = host.GetRequiredService<EngineShellRuntime>();
            await shell.StartAsync(token);
            try
            {
                await using var publishing = await host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(tenant);
                await ShellHttp.PublishAsync(publishing.ServiceProvider, Compiled.ExecutableOf("send-message@1", "send-message", Compiled.Flowchart("steps",
                    [
                        Compiled.Node("start", Compiled.Types.HttpEndpoint, [Compiled.Literal("Path", workflowPath), Compiled.Literal("SupportedMethods", new[] { "POST" }),
                            Compiled.Literal("CanStartWorkflow", true, "Boolean")]),
                        AsPublished(host, Compiled.Node("send", activity, [Compiled.Literal("Connection", new { connection = "partner", type = "http" }),
                            .. inputs.Select(input => Compiled.Literal(input.Key, input.Value, "String"))], version: "2.1.0")),
                        Compiled.Node("answer", Compiled.Types.WriteHttpResponse, [Compiled.Literal("Body", "sent", "String")]),
                        Compiled.Node("check", Compiled.Types.WriteHttpResponse, [Compiled.Literal("Body", "unknown", "String")])
                    ],
                    ("start", "Done", "send"), ("send", "Done", "answer"), ("send", "Unknown", "check"))), token);

                var response = await ShellHttp.PostAsync(host, workflowPath, token);

                Assert.Equal(200, response.StatusCode);
                return (System.Text.Encoding.UTF8.GetString(response.Body), partner.Calls);
            }
            finally
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await shell.StopAsync(stop.Token);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    /// <summary>Pins the installed activity's contract as the publisher does, with a result that is required.</summary>
    private static ExecutableNode AsPublished(IServiceProvider host, ExecutableNode node)
    {
        using var scope = host.CreateScope();
        var activity = Assert.Single(scope.ServiceProvider.GetRequiredService<Elsa.Activities.IActivityRegistry>().All,
            candidate => candidate.Descriptor.Type == node.ActivityType).Descriptor;
        var kind = Elsa.Activities.ActivityRegistry.CatalogConsumer;
        var payload = JsonSerializer.SerializeToElement(new { type = activity.Type });
        var contract = new ActivityContract(activity.Type, activity.Version, kind, payload,
            activity.Inputs.Select(input => new ActivityInputContract(input.Key, input.Key, new(input.Type), isRequired: false, isNullable: true,
                hasDefault: false, defaultValue: null, ActivityValuePolicy.Default, connectionType: input.ConnectionType)),
            new ActivityResultContract(new(activity.Result!.Type), isRequired: true, ActivityValuePolicy.Default,
                activity.Outputs.Select(output => new ActivityResultProjectionContract(output.Key, output.Path!, new(output.Type), output.IsRequired, ActivityValuePolicy.Default))),
            ["Done", "Unknown"], new ActivityActivationRequirement(kind, activity.Type));
        return new(node.ExecutableNodeId, node.ExecutableNodeId, activity.Type, activity.Version, new RuntimeActivityDescriptor(kind, "1", payload),
            node.InputBindings, new Dictionary<string, string>(), activityContract: contract);
    }

    [Fact]
    public async Task Connection_admission_is_isolated_across_overlapping_invocations_and_lives_through_disposal()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var directory = Directory.CreateTempSubdirectory("engine-installed-connection-scope");
        try
        {
            await using var host = BuildHost(directory, services => services.AddScoped<InvocationProbe>());
            var tenant = new PersistenceScope(PersistenceScope.DefaultValue);
            var scopes = host.GetRequiredService<IServiceScopeFactory>();
            await using (var setup = await scopes.CreateAsyncScopeAsync(tenant))
            {
                await setup.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
                var manager = ConnectionSetupCaller.ForTenant(setup.ServiceProvider, tenant.Value);
                await manager.CreateAsync(tenant.Value, new()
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
            ActivationRegistration = FixtureLeafInvocation.Registration(Alias, typeof(InvocationProbeActivity), services => ActivatorUtilities.CreateInstance<InvocationProbeActivity>(services))
        };

    private static ServiceProvider BuildHost(DirectoryInfo directory, Action<IServiceCollection>? configure = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Elsa:Secrets:EncryptionKey"] = "engine-installed-connection-testing-key"
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddScoped<ISecretCaller, ConnectionSetupCaller>();
        services.AddSecrets(config);
        services.AddElsaConnections(config);
        ShellHttp.Add(services, TimeSpan.FromSeconds(10));
        new HttpConnectionsFeature().ConfigureServices(services);
        var runtime = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory.FullName, "runtime.db"), Pooling = false
        }.ToString();
        EngineRuntimeFixture.Add(services, "Sqlite", runtime);
        var hosting = new WorkflowsRuntimeHostingFeature
        {
            Provider = "Sqlite", SqlitePath = Path.Combine(directory.FullName, "foundation.db")
        };
        hosting.ConfigureServices(services);
        new WorkflowsEngineFeature().ConfigureServices(services);
        Compiled.InstallActivities(services);
        Elsa.Activities.ActivityServiceCollectionExtensions.AddActivity<ConnectorPing>(services);
        new WorkflowsEngineFeature().PostConfigureServices(services);
        hosting.PostConfigureServices(services);
        configure?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    /// <summary>Accepts every message, and counts the background jobs that run at that moment.</summary>
    private sealed class MessageService(string engineDatabase, bool loseAnswer) : HttpClientHandler
    {
        public ConcurrentQueue<(string Host, string Authorization, long RunningJobs)> Calls { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await using var connection = new SqliteConnection($"Data Source={engineDatabase};Pooling=False;Mode=ReadOnly");
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM elsa_engine_worker_assignment WHERE EnteredAt IS NOT NULL AND ReceiptUntil IS NULL";
            Calls.Enqueue((request.RequestUri!.Host, request.Headers.Authorization!.ToString(), (long)(await command.ExecuteScalarAsync(cancellationToken))!));
            if (loseAnswer) throw new HttpRequestException(HttpRequestError.ResponseEnded);
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true,"channel":"C1","ts":"1.2","id":"message"}""", System.Text.Encoding.UTF8, "application/json") };
        }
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

    public sealed class InvocationProbeActivity(InvocationProbe probe) : Elsa.Activities.Activity<int>
    {
        protected override async ValueTask<Elsa.Activities.ActivityTransition> ExecuteAsync(Elsa.Activities.ActivityExecutionContext context)
        {
            try
            {
                await probe.ApplyAsync(context.CancellationToken);
                Assert.True(probe.Mask.HasRegistrations($"{context.ActivityId}@{context.IterationPath}"));
                probe.Entered.SetResult();
            }
            catch (Exception error)
            {
                probe.Entered.TrySetException(error);
                throw;
            }

            if (probe.Hold)
                await probe.Release.Task.WaitAsync(context.CancellationToken);
            return Complete(204);
        }
    }

    /// <summary>A connector activity: it applies its bound connection to a request and answers the status code.</summary>
    [Elsa.Activities.Activity(Alias)]
    [Elsa.Activities.Version("1.0.0")]
    public sealed class ConnectorPing(IHttpConnectionApplicator connections, IHttpClientFactory clients) : Elsa.Activities.Activity<int>
    {
        [Elsa.Activities.ActivityInput(Key = "connection")]
        [Elsa.Activities.ActivityConnection(ConnectionType = "http")]
        public ConnectionReference? Connection { get; set; }

        [Elsa.Activities.ActivityInput(Key = "url")]
        public string Url { get; set; } = "";

        protected override async ValueTask<Elsa.Activities.ActivityTransition> ExecuteAsync(Elsa.Activities.ActivityExecutionContext context)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Url);
            await connections.ApplyAsync(request, Connection, context.CancellationToken);
            // The named client a connector activity creates, as the Integrations SDK's ConnectorActivity does.
            using var client = clients.CreateClient(Elsa.Activities.Http.Sending.HttpActivityConstants.HttpClientName);
            using var response = await client.SendAsync(request, context.CancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"The partner refused {request.Headers.Authorization} with {(int)response.StatusCode}.");
            return Complete((int)response.StatusCode);
        }
    }
}
