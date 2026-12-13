using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using CShells;
using Elsa.ActorFoundation.Hosting;
using Elsa.Api.AspNetCore;
using Elsa.Expressions;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Publishing.Api.Authorization;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.KernelApi;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Kernel.Foundation.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Atomic admission (PostgreSQL): a published start's birth commits in the transaction that share-locks its activation's open protection row, with no pin (#6350).</summary>
public sealed partial class KernelPublishedExecuteTests
{
    private const string SharedDatabase = "KERNEL_EXECUTE_SHARED_POSTGRES";

    [Fact]
    public void Atomic_admission_is_refused_at_composition_without_the_PostgreSQL_kernel()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new WorkflowsRuntimeKernelHostingFeature
        {
            Provider = "Sqlite", SqlitePath = "atomic-admission-refused.db", AtomicAdmission = true
        }.ConfigureServices(new ServiceCollection()));
        Assert.Contains("Atomic admission requires a kernel store that supports it", refused.Message, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task PostgreSql_atomic_admission_refuses_to_start_on_separate_stores()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)), "Requires two dedicated PostgreSQL databases.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = await BuildAtomicHostAsync(Environment.GetEnvironmentVariable(FoundationDatabase)!,
            Environment.GetEnvironmentVariable(RuntimeDatabase)!, null, deadline.Token);
        await using (var runtime = await app.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope))
            await runtime.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(deadline.Token);
        var shell = app.Services.GetRequiredService<KernelShellRuntime>();
        try
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => shell.StartAsync(deadline.Token));
            Assert.Contains("same database and connection string", refused.Message, StringComparison.Ordinal);
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    [SkippableFact]
    public async Task PostgreSql_atomic_admission_commits_the_birth_under_the_protection_row_and_refuses_at_the_commit_edge()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync("atomic_admission", token);
        var shared = database.ConnectionString;
        var edge = new SlotLockEdge();
        await using var app = await BuildAtomicHostAsync(shared, shared, edge, token);
        var accepted = ExecutableOf("atomic-accepted", "atomic-accepted", Sequence("sequence",
            SetOutput("output", "message", Literal("value", "one transaction"))));
        var retracted = ExecutableOf("atomic-retracted", "atomic-retracted", Sequence("sequence",
            SetOutput("output", "message", Literal("value", "never runs"))));
        // Deployment order of the shared store: the Actor Foundation installs into the empty database, then Runtime migrates.
        await Kernel.Foundation.Postgres.PostgresPreviewHosting.InstallShippedAsync(
            new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(shared).Options,
            Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null, token);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        await stores.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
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

        var shell = app.Services.GetRequiredService<KernelShellRuntime>();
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
            var actor = new Contract.ActorRef(Assert.IsType<string>(receipt.WorkflowExecutionId));
            var bound = EmbeddedTenant.Bind(Scope.Value);
            var reads = await shell.ReadAsync(token);
            Contract.ActorView? view;
            do
            {
                await Task.Delay(50, token);
                view = await reads.GetAsync(bound, actor, token);
            } while (view is null || view.Header.Status == Contract.ActorStatus.Running);
            Assert.Equal(Contract.ActorStatus.Finished, view.Header.Status);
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
            while (await reads.GetAsync(bound, new(second), token) is not { Header.Status: Contract.ActorStatus.Finished })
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

            async Task<AtomicRows> RowsAsync() => await stores.GetRequiredService<RuntimeDbContext>().Database.SqlQueryRaw<AtomicRows>("""
                SELECT (SELECT count(*) FROM "RuntimeKernelExecutablePins") AS "Pins",
                    (SELECT count(*) FROM "FoundationRootBirths") AS "Births",
                    (SELECT count(*) FROM "FoundationPreparedRootStarts") AS "Prepared"
                """).SingleAsync(token);
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    private sealed record AtomicRows(long Pins, long Births, long Prepared);

    private const string SharedDatabaseRequired =
        "Requires KERNEL_EXECUTE_SHARED_POSTGRES: a PostgreSQL connection that may create and drop databases.";

    // Runtime and the kernel share one database in these tests. Each test creates its own and drops it afterwards.
    private sealed class SharedPostgresDatabase(string maintenance, string name) : IAsyncDisposable
    {
        public string ConnectionString { get; } = new Npgsql.NpgsqlConnectionStringBuilder(maintenance) { Database = name }.ToString();

        public static async Task<SharedPostgresDatabase> CreateAsync(string prefix, CancellationToken token)
        {
            var maintenance = Environment.GetEnvironmentVariable(SharedDatabase)!;
            var name = $"{prefix}_{Guid.NewGuid():N}";
            await ExecuteAsync(maintenance, $"CREATE DATABASE \"{name}\"", token);
            return new(maintenance, name);
        }

        public async ValueTask DisposeAsync()
        {
            Npgsql.NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(maintenance, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", CancellationToken.None);
        }

        private static async Task ExecuteAsync(string connectionString, string sql, CancellationToken token)
        {
            await using var connection = new Npgsql.NpgsqlConnection(connectionString);
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(token);
        }
    }

    // A durably admitted start is a row another transaction wrote into the owner's inbox. Without a hint the owner finds
    // the row at its next periodic poll, up to a second later. The test shows that such a start runs promptly on one
    // node. It does not show a hint that crosses nodes; the runtime cluster checks cover the signal between nodes.
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostgreSql_durable_start_runs_without_waiting_for_the_owners_poll(bool atomicAdmission)
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync(atomicAdmission ? "durable_wake_atomic" : "durable_wake_leased", token);
        var shared = database.ConnectionString;
        await using var app = await BuildAtomicHostAsync(shared, shared, null, token, atomicAdmission: atomicAdmission);
        var waiting = ExecutableOf("wake-waiting", "wake-waiting", Sequence("sequence",
            Node("delay", Types.Delay, [Literal("Duration", "00:00:00.100", "TimeSpan")])));
        await Kernel.Foundation.Postgres.PostgresPreviewHosting.InstallShippedAsync(
            new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(shared).Options,
            Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null, token);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        var runtime = stores.GetRequiredService<RuntimeDbContext>();
        await runtime.Database.MigrateAsync(token);
        await stores.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(waiting, token);
        var id = waiting.Identity;
        var now = DateTimeOffset.UtcNow;
        var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
            id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
        var activated = await stores.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(
            new(waiting, source, "default", "publish-" + id.DefinitionId, WorkflowActivationSource.Publishing, 0), token);
        Assert.True(activated.Succeeded, activated.Diagnostic);

        var shell = app.Services.GetRequiredService<KernelShellRuntime>();
        await shell.StartAsync(token);
        try
        {
            await app.StartAsync(token);
            var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
            using var http = new HttpClient { BaseAddress = new(address) };
            // Two runs to the end first, and every partition owned: every path is warm and no start waits for a
            // partition to be taken.
            for (var warm = 0; warm < 2; warm++) await RunAsync();
            while (await runtime.Database.SqlQuery<int>($"""SELECT count(*)::integer AS "Value" FROM "Partitions" WHERE "Owner" IS NULL""").SingleAsync(token) != 0)
                await Task.Delay(50, token);

            // Eight starts on an idle store, one after the other. The owner polls its inbox once a second. A start that
            // waits for that poll commits its first turn about 700 ms after the request here, because each request
            // follows the previous run's end, which follows a poll. Told at once, the owner commits the first turn
            // well within 250 ms, and the run ends about 100 ms later, when its timer fires from memory. Six of eight
            // must make each bound, so one stall of the test machine does not fail the test, and no start that waited
            // for the poll can pass.
            List<(TimeSpan FirstTurn, TimeSpan Finished)> runs = [];
            for (var index = 0; index < 8; index++)
            {
                runs.Add(await RunAsync());
                await Task.Delay(170, token);
            }
            var report = string.Join(", ", runs.Select(run => $"{run.FirstTurn.TotalMilliseconds:F0}/{run.Finished.TotalMilliseconds:F0}"));
            Assert.True(runs.Count(run => run.FirstTurn < TimeSpan.FromMilliseconds(250)) >= 6, "First turn after (ms first turn/finished): " + report);
            Assert.True(runs.Count(run => run.Finished < TimeSpan.FromMilliseconds(100 + 250)) >= 6, "Finished after (ms first turn/finished): " + report);

            async Task<(TimeSpan FirstTurn, TimeSpan Finished)> RunAsync()
            {
                var asked = System.Diagnostics.Stopwatch.GetTimestamp();
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{id.ArtifactId}/execute")
                    { Content = JsonContent.Create(new { }) };
                request.Headers.Add("X-Fixture-Subject", "accepted");
                using var response = await http.SendAsync(request, token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
                // Durable admission: the receipt carries no outcome of a turn.
                Assert.Null(receipt.PersistenceOutcome);
                var reference = Assert.IsType<string>(receipt.WorkflowExecutionId);
                TimeSpan? firstTurn = null;
                while (true)
                {
                    var revision = await runtime.Database.SqlQuery<long?>($"""
                        SELECT (SELECT CASE WHEN instance."FoundationTerminalRevision" IS NULL THEN instance."Revision" ELSE -1 END
                            FROM "Instances" instance JOIN "FoundationRootBirths" birth
                                ON birth."Actor" = instance."Id" AND birth."Partition" = instance."Partition"
                            WHERE birth."Reference" = {reference}) AS "Value"
                        """).SingleAsync(token);
                    var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(asked);
                    if (revision is not null) firstTurn ??= elapsed;
                    if (revision == -1) return (firstTurn!.Value, elapsed);
                    await Task.Delay(5, token);
                }
            }
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    // A null foundation shares the Runtime store's connection; a null setting leaves it to the host's defaults (#6350).
    private static async Task<WebApplication> BuildAtomicHostAsync(string? foundation, string runtime, SlotLockEdge? edge, CancellationToken token,
        bool? firstTurn = false, int? owners = 1, Func<Kernel.Native.Workflow, bool>? eligible = null,
        Func<StartPublishedInlineRun, StartPublishedInlineRun>? inlineRoute = null, bool? atomicAdmission = true,
        bool cacheExecutables = false, bool? groupCommit = null, int? groupCommitInFlight = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddElsaEndpoints();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddAuthentication("KernelExecuteFixture").AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("KernelExecuteFixture", _ => { });
        builder.Services.AddFoundationIdentityAbstractions(options => options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal)
            { "KernelExecuteFixture" });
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
        KernelRuntimeFixture.Add(builder.Services, "PostgreSql", runtime, cacheExecutables);
        if (edge is not null)
            builder.Services.ConfigureDbContext<RuntimePostgreSqlDbContext>(options => options.AddInterceptors(edge, new CommitEdge(edge)));
        var retainedApi = new WorkflowsRuntimeKernelRetainedApiFeature();
        retainedApi.ConfigureServices(builder.Services);
        var kernel = new WorkflowsRuntimeKernelFeature();
        kernel.ConfigureServices(builder.Services);
        Compiled.RegisterFixtureActivities(builder.Services);
        configureServices?.Invoke(builder.Services);
        var kernelHosting = new WorkflowsRuntimeKernelHostingFeature
        {
            Provider = "PostgreSql", PostgresConnectionString = foundation, AtomicAdmission = atomicAdmission,
            AtomicFirstTurn = firstTurn, AtomicFirstTurnOwners = owners, AtomicGroupCommit = groupCommit,
            AtomicGroupCommitInFlight = groupCommitInFlight
        };
        kernelHosting.ConfigureServices(builder.Services);
        kernel.PostConfigureServices(builder.Services);
        retainedApi.PostConfigureServices(builder.Services);
        if (eligible is not null || inlineRoute is not null)
        {
            // The feature's own dispatcher, with the test's gate and a wrapper around the route to the local owner.
            var registered = builder.Services.Last(item => item.ServiceType == typeof(IWorkflowExecutionStartService));
            builder.Services.Remove(registered);
            builder.Services.AddScoped<IWorkflowExecutionStartService>(services =>
            {
                var shell = services.GetRequiredService<KernelShellRuntime>();
                StartPublishedInlineRun route = shell.StartDurableInlinePublishedAsync;
                var dispatcher = new KernelPublishedRunDispatcher(services.GetRequiredService<IServiceScopeFactory>(),
                    services.GetRequiredService<KernelServing>(), Scope, shell.StartPublishedAsync, null, fencesPublicationAtAdmission: true,
                    inlineRoute?.Invoke(route) ?? route, eligible);
                return new WorkflowExecutionStartService(dispatcher, services.GetRequiredService<IWorkflowExecutableStore>(),
                    services.GetRequiredService<IHttpContextAccessor>(), services.GetRequiredService<NormalizedPrincipalValidator>());
            });
        }
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        retainedApi.MapEndpoints(app, app.Environment);
        kernelHosting.MapEndpoints(app, app.Environment);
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
            if (FailPinReads && command.CommandText.Contains("RuntimeKernelExecutablePins", StringComparison.Ordinal))
                throw new TimeoutException("Fixture: the pin store cannot be read.");
            // Only the shared admission saves the search path before it calls the Actor Foundation write.
            if (LoseNextAdmissionCommit && command.CommandText.Contains("current_setting('search_path')", StringComparison.Ordinal))
            {
                LoseNextAdmissionCommit = false;
                Admission = command.Transaction;
            }
            if (BeforeSlotLock is { } callback && command.CommandText.Contains("activation_slot", StringComparison.Ordinal) &&
                command.CommandText.Contains("FOR SHARE", StringComparison.Ordinal))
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

    private sealed class CommitEdge(SlotLockEdge edge) : DbTransactionInterceptor
    {
        // LoseNextGroupCommit: the first transaction that inserted two or more births is a group commit (#6350).
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!edge.LoseNextGroupCommit) return result;
            await using var command = transaction.Connection!.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT count(*) FROM public."FoundationRootBirths" WHERE xmin = pg_catalog.xid(pg_catalog.pg_current_xact_id())
                """;
            if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) >= 2) edge.ArmGroupLoss(transaction);
            return result;
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) => edge.Lose(transaction)
            ? Task.FromException(new TimeoutException("Fixture: the commit acknowledgement was lost."))
            : Task.CompletedTask;
    }
}
