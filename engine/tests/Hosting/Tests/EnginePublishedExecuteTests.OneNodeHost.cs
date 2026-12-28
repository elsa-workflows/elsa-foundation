using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Elsa.Activities;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed partial class EnginePublishedExecuteTests
{
    // One node on an idle store, served over HTTP, and every partition owned: no stimulus waits for a partition to be
    // taken. It runs the last of the published workflows. prepareStore changes the store before the node starts. AddNodeAsync adds
    // a second node on the same store.
    private sealed class OneNodeHost : IAsyncDisposable
    {
        internal const long Ended = -1;

        private readonly ServerTestDatabase _database;
        private readonly bool _atomicAdmission;
        private readonly int _owners;
        private readonly bool _ownsDatabase;
        private readonly string _artifact;
        private readonly Action<IServiceCollection>? _configureServices;
        private readonly Action<WorkflowsRuntimeHostingFeature>? _configureHosting;
        private WebApplication _app;
        private AsyncServiceScope _stores;
        private HttpClient _http;

        private OneNodeHost(ServerTestDatabase database, WebApplication app, AsyncServiceScope stores, bool atomicAdmission, int owners, string artifact,
            Action<IServiceCollection>? configureServices, Action<WorkflowsRuntimeHostingFeature>? configureHosting, bool ownsDatabase = true)
        {
            (_database, _app, _stores, _atomicAdmission, _owners, _artifact, _configureServices, _configureHosting, _ownsDatabase) =
                (database, app, stores, atomicAdmission, owners, artifact, configureServices, configureHosting, ownsDatabase);
            _http = new HttpClient();
        }

        /// <summary>Reads the engine's tables.</summary>
        internal async Task<T> QueryAsync<T>(Func<EngineDbContext, Task<T>> read)
        {
            await using var engine = ServerTestDatabase.OpenEngine(_database.ConnectionString);
            return await read(engine);
        }

        internal IServiceProvider Services => _app.Services;

        internal IWorkflowEvents Events => Services.GetRequiredService<IWorkflowEvents>();

        internal static async Task<OneNodeHost> StartAsync(string name, bool atomicAdmission, WorkflowExecutable[] executables,
            CancellationToken token, int owners = 1, Func<EngineDbContext, Task>? prepareStore = null,
            Action<IServiceCollection>? configureServices = null, Action<WorkflowsRuntimeHostingFeature>? configureHosting = null)
        {
            ServerTestDatabase.RequireServer();
            var database = await ServerTestDatabase.CreateAsync(name, token);
            try
            {
                return await StartAsync(database, atomicAdmission, executables, owners, prepareStore, configureServices, configureHosting, token);
            }
            catch
            {
                await database.DisposeAsync();
                throw;
            }
        }

        private static async Task<OneNodeHost> StartAsync(ServerTestDatabase database, bool atomicAdmission, WorkflowExecutable[] executables,
            int owners, Func<EngineDbContext, Task>? prepareStore, Action<IServiceCollection>? configureServices,
            Action<WorkflowsRuntimeHostingFeature>? configureHosting, CancellationToken token)
        {
            var app = await BuildAsync(database, atomicAdmission, owners, configureHosting, configureServices, token);
            await app.Services.GetRequiredService<EngineShellRuntime>().PrepareStoreAsync(token);
            var stores = await app.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
            await stores.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
            foreach (var executable in executables) await PublishAsync(stores.ServiceProvider, executable, token);

            if (prepareStore is not null)
            {
                await using var engine = ServerTestDatabase.OpenEngine(database.ConnectionString);
                await prepareStore(engine);
            }

            var host = new OneNodeHost(database, app, stores, atomicAdmission, owners, executables[^1].Identity.ArtifactId, configureServices, configureHosting);
            await host.ServeAsync(token);
            return host;
        }

        /// <summary>Publishes a workflow, or replaces the one that its definition has at <paramref name="replaces"/>. Returns the slot's revision.</summary>
        internal async Task<long> PublishAsync(WorkflowExecutable executable, CancellationToken token, long replaces = 0)
        {
            await using var scope = await Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
            return await PublishAsync(scope.ServiceProvider, executable, token, replaces);
        }

        private static async Task<long> PublishAsync(IServiceProvider services, WorkflowExecutable executable, CancellationToken token, long replaces = 0)
        {
            var id = executable.Identity;
            await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
            var now = DateTimeOffset.UtcNow;
            var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
                id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
            var activated = await services.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(
                new(executable, source, "default", $"publish-{id.DefinitionId}{(replaces == 0 ? null : "-" + replaces)}", WorkflowActivationSource.Publishing,
                    replaces), token);
            Assert.True(activated.Succeeded, activated.Diagnostic);
            return activated.Slot.Revision;
        }

        /// <summary>Unpublishes the workflow that its definition has at <paramref name="revision"/>: 1 after a first publication.</summary>
        internal async Task UnpublishAsync(WorkflowExecutable executable, CancellationToken token, long revision = 1)
        {
            await using var scope = await Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
            var retracted = await scope.ServiceProvider.GetRequiredService<IWorkflowActivationCoordinator>().DeactivateAsync(
                new(executable, "default", WorkflowActivationSource.Publishing, revision), token);
            Assert.True(retracted.Succeeded, retracted.Diagnostic);
        }

        /// <summary>Another node on the same store, which serves what the first one published. Dispose it before the first one.</summary>
        internal async Task<OneNodeHost> AddNodeAsync(CancellationToken token)
        {
            var app = await BuildAsync(_database, _atomicAdmission, _owners, _configureHosting, _configureServices, token);
            var stores = await app.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
            var node = new OneNodeHost(_database, app, stores, _atomicAdmission, _owners, _artifact, _configureServices, _configureHosting, ownsDatabase: false);
            await node.ServeAsync(token);
            return node;
        }

        /// <summary>Stops the node and starts another one, on the same store. It keeps its hosting settings unless <paramref name="configure"/> gives it others.</summary>
        internal async Task RestartAsync(Action<WorkflowsRuntimeHostingFeature>? configure, CancellationToken token)
        {
            await StopAsync();
            _app = await BuildAsync(_database, _atomicAdmission, _owners, configure ?? _configureHosting, _configureServices, token);
            _stores = await Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
            _http = new HttpClient();
            await ServeAsync(token);
        }

        private static Task<WebApplication> BuildAsync(ServerTestDatabase database, bool atomicAdmission, int owners,
            Action<WorkflowsRuntimeHostingFeature>? configure, Action<IServiceCollection>? configureServices, CancellationToken token) =>
            BuildAtomicHostAsync(database.ConnectionString, database.ConnectionString, null, token, atomicAdmission: atomicAdmission,
                firstTurn: owners > 1, owners: owners, configureHosting: configure, configureServices: configureServices);

        private async Task ServeAsync(CancellationToken token)
        {
            await Services.GetRequiredService<EngineShellRuntime>().StartAsync(token);
            await _app.StartAsync(token);
            _http.BaseAddress = new(Assert.Single(Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses));
            while (await QueryAsync(engine => engine.Set<PartitionEntity>().AnyAsync(partition => partition.Owner == null, token)))
                await Task.Delay(50, token);
        }

        private async Task StopAsync()
        {
            _http.Dispose();
            await Services.GetRequiredService<EngineShellRuntime>().StopAsync(CancellationToken.None);
            await _stores.DisposeAsync();
            await _app.DisposeAsync();
        }

        internal async Task<string> StartRunAsync(CancellationToken token, Dictionary<string, string>? inputs = null) =>
            Assert.IsType<string>((await ExecuteAsync(token, inputs)).WorkflowExecutionId);

        internal async Task<WorkflowExecutionStartDispatchView> ExecuteAsync(CancellationToken token, Dictionary<string, string>? inputs = null)
        {
            using var response = await SendAsync(HttpMethod.Post, ExecutePath, token, inputs is null ? null : new { inputs });
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(token)}");
            return Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
        }

        /// <summary>The run's details, as a reader who may see values gets them.</summary>
        internal async Task<WorkflowInstanceDetailsView> ReadDetailsAsync(string reference, CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/runtime/workflows/instances/{reference}");
            request.Headers.Add("X-Fixture-Subject", FixtureReadAuthorizer.PayloadSubject);
            request.Headers.Add("X-Fixture-Tenant", Scope.Value);
            request.Headers.Add("X-Fixture-Read", "yes");
            request.Headers.Add("X-Fixture-Inspect", "yes");
            request.Headers.Add("X-Fixture-Inspect-Values", "yes");
            using var response = await _http.SendAsync(request, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return Assert.IsType<WorkflowInstanceDetailsView>(await response.Content.ReadFromJsonAsync<WorkflowInstanceDetailsView>(token));
        }

        internal async Task CancelAsync(string reference, CancellationToken token)
        {
            using var response = await SendAsync(HttpMethod.Post, $"/runtime/workflows/instances/{reference}/cancel", token);
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(token)}");
        }

        internal Task<bool> IsWaitingAsync(CancellationToken token) =>
            QueryAsync(engine => engine.Set<SubscriptionEntity>().AnyAsync(token));

        internal async Task WaitForEndAsync(string reference, CancellationToken token)
        {
            while (await ReadRevisionAsync(reference, token) != Ended) await Task.Delay(5, token);
        }

        /// <summary>Null before the run's first turn and <see cref="Ended"/> after its last one.</summary>
        internal Task<long?> ReadRevisionAsync(string reference, CancellationToken token) =>
            QueryAsync(engine => InstancesOf(engine, [reference])
                .Select(instance => (long?)(instance.TerminalRevision == null ? instance.Revision : Ended)).SingleOrDefaultAsync(token));

        internal string ExecutePath => $"/runtime/workflows/executables/{_artifact}/execute";

        internal ServerTestDatabase Database => _database;

        internal async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, CancellationToken token, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (method == HttpMethod.Post) request.Content = JsonContent.Create(body ?? new { });
            request.Headers.Add("X-Fixture-Subject", "accepted");
            request.Headers.Add("X-Fixture-Tenant", Scope.Value);
            foreach (var grant in new[] { "Read", "Manage", "Inspect" }) request.Headers.Add("X-Fixture-" + grant, "yes");
            return await _http.SendAsync(request, token);
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            if (_ownsDatabase) await _database.DisposeAsync();
        }
    }
}
