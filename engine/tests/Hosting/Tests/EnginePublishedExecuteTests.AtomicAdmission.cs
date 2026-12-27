using Elsa.Workflows.Engine.Serving;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using CShells;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Api.AspNetCore;
using Elsa.Expressions;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Persistence.Core.Extensions;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Publishing.Api.Authorization;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Atomic admission (PostgreSQL): a published start's birth commits in the transaction that share-locks its activation's open protection row, with no pin (#6350).</summary>
public sealed partial class EnginePublishedExecuteTests
{
    [Fact]
    public void Atomic_admission_is_refused_at_composition_without_the_PostgreSQL_engine()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new WorkflowsRuntimeHostingFeature
        {
            Provider = "Sqlite", SqlitePath = "atomic-admission-refused.db", AtomicAdmission = true
        }.ConfigureServices(new ServiceCollection()));
        Assert.Contains("Atomic admission requires an engine store that supports it", refused.Message, StringComparison.Ordinal);
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task Atomic_admission_refuses_to_start_on_separate_stores()
    {
        ServerTestDatabase.RequireServer();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var stores = await EngineTestStores.CreateAsync(server: true, deadline.Token);
        await using var app = await BuildAtomicHostAsync(stores.Foundation!, stores.Runtime, null, deadline.Token);
        await using (var runtime = await app.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope))
            await runtime.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(deadline.Token);
        var shell = app.Services.GetRequiredService<EngineShellRuntime>();
        try
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => shell.StartAsync(deadline.Token));
            Assert.Contains("same database and connection string", refused.Message, StringComparison.Ordinal);
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task Atomic_admission_commits_the_birth_under_the_protection_row_and_refuses_at_the_commit_edge()
    {
        ServerTestDatabase.RequireServer();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var database = await ServerTestDatabase.CreateAsync("atomic_admission", token);
        var shared = database.ConnectionString;
        var edge = new SlotLockEdge();
        await using var app = await BuildAtomicHostAsync(shared, shared, edge, token);
        var accepted = ExecutableOf("atomic-accepted", "atomic-accepted", Sequence("sequence",
            SetOutput("output", "message", Literal("value", "one transaction"))));
        var retracted = ExecutableOf("atomic-retracted", "atomic-retracted", Sequence("sequence",
            SetOutput("output", "message", Literal("value", "never runs"))));
        await app.Services.GetRequiredService<EngineShellRuntime>().PrepareStoreAsync(token);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        await stores.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
        await using var engine = ServerTestDatabase.OpenEngine(shared);
        var coordinator = stores.GetRequiredService<IWorkflowActivationCoordinator>();
        foreach (var executable in new[] { accepted, retracted })
        {
            await stores.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
            var id = executable.Identity;
            var now = DateTimeOffset.UtcNow;
            var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
                id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
            var result = await coordinator.ActivateAsync(new(executable, source, "default", "publish-" + id.DefinitionId,
                WorkflowActivationSource.Publishing, 0), token);
            Assert.True(result.Succeeded, result.Diagnostic);
        }

        var shell = app.Services.GetRequiredService<EngineShellRuntime>();
        await shell.StartAsync(token);
        try
        {
            await app.StartAsync(token);
            var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
            using var http = new HttpClient { BaseAddress = new(address) };

            // Accepted: the receipt names a run that finishes. The activation's protection row covers it, so it wrote no pin.
            using var started = await ExecuteAsync(accepted.Identity.ArtifactId);
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);
            var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await started.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.Accepted), receipt.CommandDispatchStatus);
            var actor = new ActorCore.ActorRef(Assert.IsType<string>(receipt.WorkflowExecutionId));
            var bound = EmbeddedTenant.Bind(Scope.Value);
            var reads = await shell.ReadAsync(token);
            Contract.ActorView? view;
            do
            {
                await Task.Delay(50, token);
                view = await reads.GetAsync(bound, actor, token);
            } while (view is null || view.Header.Status == ActorCore.ActorStatus.Running);
            Assert.Equal(ActorCore.ActorStatus.Finished, view.Header.Status);
            var output = await Assert.IsAssignableFrom<Contract.IActorTerminalOutputReads>(reads).ReadTerminalOutputAsync(bound, actor,
                view.Header.EndedAt!.Value, includeValues: true, cancellationToken: token);
            using (var document = JsonDocument.Parse(output!.Values!))
                Assert.Equal("one transaction", document.RootElement.GetProperty("message").GetString());
            Assert.Equal(new AtomicRows(0, 1, 0), await RowsAsync());

            using var again = await ExecuteAsync(accepted.Identity.ArtifactId);
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            var second = Assert.IsType<string>((await again.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token))!.WorkflowExecutionId);
            Assert.NotEqual(actor.Id, second);
            Assert.Equal(new AtomicRows(0, 2, 0), await RowsAsync());

            // The publication is retracted after the dispatcher's look and before the admission locks the slot row.
            edge.BeforeSlotLock = async () =>
            {
                await using var retraction = await scopes.CreateAsyncScopeAsync(Scope);
                var deactivated = await retraction.ServiceProvider.GetRequiredService<IWorkflowActivationCoordinator>()
                    .DeactivateAsync(new(retracted, "default", WorkflowActivationSource.Publishing, 1), token);
                Assert.True(deactivated.Succeeded, deactivated.Diagnostic);
            };
            using var stale = await ExecuteAsync(retracted.Identity.ArtifactId);
            Assert.Null(edge.BeforeSlotLock);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Equal(new AtomicRows(0, 2, 0), await RowsAsync());
            // Both accepted runs finish. The refused start left no actor behind.
            while (await reads.GetAsync(bound, new(second), token) is not { Header.Status: ActorCore.ActorStatus.Finished })
                await Task.Delay(50, token);
            Assert.Equal(2, (await reads.ListAsync(bound, new(), cancellationToken: token)).Items.Count);

            // The COMMIT lands and its acknowledgement is lost. No pin is left to read back: the admission reads its own
            // receipt, which names an actor no other attempt can create, and answers Accepted (never a refusal that
            // invites a retry as a new start).
            edge.LoseNextAdmissionCommit = true;
            using var unsettled = await ExecuteAsync(accepted.Identity.ArtifactId);
            edge.FailPinReads = false;
            Assert.False(edge.LoseNextAdmissionCommit);
            Assert.Equal(HttpStatusCode.OK, unsettled.StatusCode);
            Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.Accepted),
                (await unsettled.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token))!.CommandDispatchStatus);
            Assert.Equal(new AtomicRows(0, 3, 0), await RowsAsync());

            using var keyed = await ExecuteAsync(accepted.Identity.ArtifactId, new { idempotencyKey = "atomic-key", inputs = new { value = "first" } });
            Assert.Equal(HttpStatusCode.OK, keyed.StatusCode);
            var keyedReceipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await keyed.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.Accepted), keyedReceipt.CommandDispatchStatus);
            using var duplicate = await ExecuteAsync(accepted.Identity.ArtifactId, new { idempotencyKey = "atomic-key", inputs = new { value = "first" } });
            Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
            var duplicateReceipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await duplicate.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.Duplicate), duplicateReceipt.CommandDispatchStatus);
            Assert.Equal(keyedReceipt.WorkflowExecutionId, duplicateReceipt.WorkflowExecutionId);
            using var conflict = await ExecuteAsync(accepted.Identity.ArtifactId, new { idempotencyKey = "atomic-key", inputs = new { value = "second" } });
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            var conflictReceipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await conflict.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            Assert.Equal("IdempotencyKeyConflict", conflictReceipt.Reason);
            Assert.Equal(new AtomicRows(0, 4, 0), await RowsAsync());

            async Task<HttpResponseMessage> ExecuteAsync(string artifact, object? body = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{artifact}/execute")
                    { Content = JsonContent.Create(body ?? new { }) };
                request.Headers.Add("X-Fixture-Subject", "accepted");
                return await http.SendAsync(request, token);
            }

            async Task<AtomicRows> RowsAsync() => new(
                await stores.GetRequiredService<RuntimeDbContext>().Set<RuntimeExecutablePinEntity>().CountAsync(token),
                await engine.Set<RootBirthEntity>().CountAsync(token),
                await engine.Set<PreparedStartEntity>().CountAsync(token));
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    private sealed record AtomicRows(int Pins, int Births, int Prepared);

    // A null foundation shares the Runtime store's connection; a null setting leaves it to the host's defaults (#6350).
    private static async Task<WebApplication> BuildAtomicHostAsync(string? foundation, string runtime, SlotLockEdge? edge, CancellationToken token,
        bool? firstTurn = false, int? owners = 1, Func<Elsa.Workflows.Engine.Model.Workflow, bool>? eligible = null,
        Func<StartPublishedInlineRun, StartPublishedInlineRun>? inlineRoute = null, bool? atomicAdmission = true,
        bool cacheExecutables = false, bool? groupCommit = null, int? groupCommitInFlight = null,
        Action<IServiceCollection>? configureServices = null, Action<WorkflowsRuntimeHostingFeature>? configureHosting = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddElsaEndpoints();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddAuthentication("EngineExecuteFixture").AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("EngineExecuteFixture", _ => { });
        builder.Services.AddFoundationIdentityAbstractions(options => options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal)
            { "EngineExecuteFixture" });
        builder.Services.AddPermissionContributor<WorkflowPublishingPermissionContributor>();
        builder.Services.ReplaceCurrentSubjectPermissionAuthorizer<FixtureReadAuthorizer>();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IWorkflowExecutableStartPolicy>(new FixturePolicy());
        builder.Services.AddSingleton<IPermissionResourceHandler, FixtureRunPolicy>();
        builder.Services.AddSingleton<IWellKnownTypeRegistry, FixtureTypes>();
        builder.Services.AddSingleton(new ShellSettings(new ShellId("default")));
        new ExpressionsFeature().ConfigureServices(builder.Services);
        builder.Services.AddSingleton<IPortableExpressionHandler>(new FixtureExpressions());
        builder.Services.AddSingleton(new WorkflowHttpEndpointSettings("/fixture/workflows", TimeSpan.FromSeconds(3), 4096,
            (context, _, _) => { context.Response.StatusCode = 504; return ValueTask.CompletedTask; }));
        EngineRuntimeFixture.Add(builder.Services, ServerTestDatabase.Provider, runtime, cacheExecutables);
        if (edge is not null)
            EngineRuntimeFixture.Intercept(builder.Services, edge, new CommitEdge(edge, runtime));
        var retainedApi = new WorkflowsRuntimeApiFeature();
        retainedApi.ConfigureServices(builder.Services);
        var engine = new WorkflowsEngineFeature();
        engine.ConfigureServices(builder.Services);
        Compiled.InstallActivities(builder.Services);
        configureServices?.Invoke(builder.Services);
        var engineHosting = new WorkflowsRuntimeHostingFeature
        {
            Provider = ServerTestDatabase.Provider, ConnectionString = foundation, AtomicAdmission = atomicAdmission,
            AtomicFirstTurn = firstTurn, AtomicFirstTurnOwners = owners, AtomicGroupCommit = groupCommit,
            AtomicGroupCommitInFlight = groupCommitInFlight
        };
        configureHosting?.Invoke(engineHosting);
        engineHosting.ConfigureServices(builder.Services);
        engine.PostConfigureServices(builder.Services);
        retainedApi.PostConfigureServices(builder.Services);
        if (eligible is not null || inlineRoute is not null)
        {
            // The feature's own dispatcher, with the test's gate and a wrapper around the route to the local owner.
            var registered = builder.Services.Last(item => item.ServiceType == typeof(IWorkflowExecutionStartService));
            builder.Services.Remove(registered);
            builder.Services.AddScoped<IWorkflowExecutionStartService>(services =>
            {
                var shell = services.GetRequiredService<EngineShellRuntime>();
                StartPublishedInlineRun route = shell.StartDurableInlinePublishedAsync;
                var dispatcher = new EnginePublishedRunDispatcher(services.GetRequiredService<IServiceScopeFactory>(),
                    services.GetRequiredService<EngineServing>(), Scope, shell.StartPublishedAsync, null, fencesPublicationAtAdmission: true,
                    inlineRoute?.Invoke(route) ?? route, eligible);
                return new WorkflowExecutionStartService(dispatcher, services.GetRequiredService<IWorkflowExecutableStore>(),
                    services.GetRequiredService<IHttpContextAccessor>(), services.GetRequiredService<NormalizedPrincipalValidator>());
            });
        }
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        retainedApi.MapEndpoints(app, app.Environment);
        engineHosting.MapEndpoints(app, app.Environment);
        await Task.CompletedTask.WaitAsync(token);
        return app;
    }

    // Witnesses on the Runtime context. BeforeSlotLock runs once, just before the admission transaction share-locks
    // the activation slot row. LoseNextAdmissionCommit fails the acknowledgement of the next shared admission's COMMIT
    // after it landed, and every pin read after that until FailPinReads is cleared.
    private sealed class SlotLockEdge : DbCommandInterceptor
    {
        public Func<Task>? BeforeSlotLock { get; set; }
        public bool LoseNextAdmissionCommit { get; set; }
        public bool FailPinReads { get; set; }
        internal DbTransaction? Admission { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (FailPinReads && command.CommandText.Contains("elsa_runtime_executable_pin AS", StringComparison.Ordinal))
                throw new TimeoutException("Fixture: the pin store cannot be read.");
            // Only the shared admission locks the slot it was started from.
            var locksSlot = command.CommandText.Contains("activation_slot", StringComparison.Ordinal) &&
                (command.CommandText.Contains("FOR SHARE", StringComparison.Ordinal) || command.CommandText.Contains("REPEATABLEREAD", StringComparison.Ordinal));
            if (LoseNextAdmissionCommit && locksSlot)
            {
                LoseNextAdmissionCommit = false;
                Admission = command.Transaction;
            }
            if (BeforeSlotLock is { } callback && locksSlot)
            {
                BeforeSlotLock = null;
                // The retraction must not need a row the admission already locked. A wait here would be a deadlock.
                await callback().WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }

        public bool LoseNextGroupCommit { get; set; }
        internal bool LostGroupCommit { get; private set; }
        private DbTransaction? _group;

        internal void ArmGroupLoss(DbTransaction transaction)
        {
            LoseNextGroupCommit = false;
            _group = transaction;
        }

        internal bool Lose(DbTransaction committed)
        {
            if (ReferenceEquals(_group, committed))
            {
                _group = null;
                LostGroupCommit = true;
                return true;
            }
            if (!ReferenceEquals(Admission, committed)) return false;
            Admission = null;
            FailPinReads = true;
            return true;
        }
    }

    private sealed class CommitEdge(SlotLockEdge edge, string connection) : DbTransactionInterceptor
    {
        // LoseNextGroupCommit: the first transaction that inserted two or more births is a group commit (#6350).
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!edge.LoseNextGroupCommit) return result;
            var births = new List<string>();
            await using (var command = transaction.Connection!.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT birth.* FROM elsa_engine_root birth";
                await using var rows = await command.ExecuteReaderAsync(cancellationToken);
                while (await rows.ReadAsync(cancellationToken)) births.Add((string)rows["Reference"]);
            }
            // What nobody else sees yet is this transaction's own.
            await using var engine = ServerTestDatabase.OpenEngine(connection);
            var committed = await engine.Set<RootBirthEntity>().Select(birth => birth.Reference).ToListAsync(cancellationToken);
            if (births.Except(committed).Count() >= 2) edge.ArmGroupLoss(transaction);
            return result;
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) => edge.Lose(transaction)
            ? Task.FromException(new TimeoutException("Fixture: the commit acknowledgement was lost."))
            : Task.CompletedTask;
    }
}
