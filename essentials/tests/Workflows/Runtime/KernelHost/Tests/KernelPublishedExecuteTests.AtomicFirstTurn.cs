using System.Collections.Concurrent;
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
using Elsa.Persistence.Core.Models;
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
using Declared = Elsa.Activities;


namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Atomic first turn (PostgreSQL): an eligible published Balanced start runs its first burst and commits it in one transaction, covered by its activation's protection row.</summary>
public sealed partial class KernelPublishedExecuteTests
{
    [Theory]
    [InlineData(false, true, 1, "requires atomic admission")]
    [InlineData(true, false, 2, "One to four local owners")]
    [InlineData(true, true, 0, "One to four local owners")]
    [InlineData(true, true, 5, "One to four local owners")]
    public void Atomic_first_turn_settings_are_refused_at_composition(bool admission, bool firstTurn, int owners, string reason)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new WorkflowsRuntimeKernelHostingFeature
        {
            Provider = "PostgreSql", PostgresConnectionString = "Host=localhost;Database=never-opened",
            AtomicAdmission = admission, AtomicFirstTurn = firstTurn, AtomicFirstTurnOwners = owners
        }.ConfigureServices(new ServiceCollection()));
        Assert.Contains(reason, refused.Message, StringComparison.Ordinal);
    }

    private const string CredentialLeafAlias = "Tests.CredentialLeaf";
    private const string DummyCredential = "fixture-value";
    private const string UnlistedOutcome = "fixture-unlisted-outcome";

    [SkippableFact]
    public async Task PostgreSql_published_leaf_resolves_credentials_after_recording_and_keeps_invalid_outcomes_value_free()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync("credential_first_turn", token);
        var connection = database.ConnectionString;
        var burstAttempts = 0;
        await using var app = await BuildAtomicHostAsync(connection, connection, null, token, firstTurn: true,
            inlineRoute: _ => (_, _, _, _) =>
            {
                Interlocked.Increment(ref burstAttempts);
                return ValueTask.FromResult(new InlineStartOutcome(InlineStartDisposition.Unavailable));
            },
            configureServices: services =>
            {
                Declared.ActivityServiceCollectionExtensions.AddActivity<CredentialLeaf>(services);
                services.AddScoped<Declared.IActivityRegistry>(provider => FixtureActivityRegistry(KernelHostCapabilities.All,
                    additional: provider.GetServices<Declared.ActivityRegistration>()));
                services.AddSingleton<RecordingCredentialResolver>();
                services.AddSingleton<IRuntimeSecretResolver>(provider => provider.GetRequiredService<RecordingCredentialResolver>());
            });
        await Kernel.Foundation.Postgres.PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(
            new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(connection).Options,
            Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null, sharedDatabase: false, token);

        var binding = new RuntimeInputBinding("Credential", new ValueTypeDescriptor("String"),
            new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true, requiresEncryption: true),
            RuntimeInputBindingSource.SecretRead, secret: new RuntimeSecretReference("fixture-credential"));
        var leaf = Node("credential", CredentialLeafAlias, [binding], descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var executable = ExecutableOf("credential-first-turn", "credential-first-turn", leaf);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        await stores.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
        await stores.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
        var id = executable.Identity;
        var now = DateTimeOffset.UtcNow;
        var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
            id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
        var activated = await stores.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(
            new(executable, source, "default", "publish-credential-first-turn", WorkflowActivationSource.Publishing, 0), token);
        Assert.True(activated.Succeeded, activated.Diagnostic);

        var shell = app.Services.GetRequiredService<KernelShellRuntime>();
        await shell.StartAsync(token);
        try
        {
            await app.StartAsync(token);
            var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
            using var http = new HttpClient { BaseAddress = new(address) };
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{id.ArtifactId}/execute")
            {
                Content = JsonContent.Create(new { })
            };
            request.Headers.Add("X-Fixture-Subject", "accepted");
            using var response = await http.SendAsync(request, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            var actor = new Contract.ActorRef(Assert.IsType<string>(receipt.WorkflowExecutionId));
            var reads = await shell.ReadAsync(token);
            var bound = EmbeddedTenant.Bind(Scope.Value);
            while (await reads.GetAsync(bound, actor, token) is not { Header.Status: Contract.ActorStatus.Faulted })
                await Task.Delay(25, token);

            Assert.Equal(0, Volatile.Read(ref burstAttempts));
            var resolver = app.Services.GetRequiredService<RecordingCredentialResolver>();
            Assert.Equal(("fixture-credential", actor), Assert.Single(resolver.Calls));
            var history = await reads.TailAsync(bound, actor, cancellationToken: token);
            var diagnostic = Assert.Single(history.Items, entry => entry.Entry.Contains("hosted.outcome-undeclared", StringComparison.Ordinal)).Entry;
            Assert.Contains("finished on an undeclared outcome", diagnostic, StringComparison.Ordinal);
            Assert.DoesNotContain(UnlistedOutcome, diagnostic, StringComparison.Ordinal);
            Assert.DoesNotContain(DummyCredential, diagnostic, StringComparison.Ordinal);
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    [Declared.Activity(CredentialLeafAlias), Declared.Version("1.0.0"), Declared.ActivityOutcome("Done")]
    [Declared.EffectFree, Declared.ActivitySideEffectProfile(Declared.SideEffectProfile.ReplaySafe)]
    public sealed class CredentialLeaf : Declared.Activity<bool>
    {
        [Declared.ActivityInput(IsCredential = true)]
        public string? Credential { get; set; }

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(true, Credential == DummyCredential ? UnlistedOutcome : "Done"));
    }

    private sealed class RecordingCredentialResolver(IServiceScopeFactory scopes) : IRuntimeSecretResolver
    {
        public ConcurrentQueue<(string Name, Contract.ActorRef? RecordedActor)> Calls { get; } = new();

        public async ValueTask<RuntimeSecretResolution> ResolveAsync(RuntimeSecretResolutionRequest request, CancellationToken cancellationToken)
        {
            // Read the committed birth from a separate connection. The run projection may wait for a later turn.
            await using var scope = await scopes.CreateAsyncScopeAsync(new PersistenceScope(request.TenantId));
            var store = scope.ServiceProvider.GetRequiredService<RuntimeDbContext>();
            var reference = await store.Database.SqlQueryRaw<string>(
                """
                SELECT "Reference" AS "Value" FROM "FoundationRootBirths"
                """)
                .SingleOrDefaultAsync(cancellationToken);
            Calls.Enqueue((request.Reference.Name, reference is null ? null : new Contract.ActorRef(reference)));
            return RuntimeSecretResolution.Success(DummyCredential);
        }
    }

    [SkippableTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task PostgreSql_atomic_first_turn_commits_the_first_burst_with_its_pin(int owners)
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync("atomic_first_turn", token);
        var shared = database.ConnectionString;
        var edge = new SlotLockEdge();
        await using var app = await BuildAtomicHostAsync(shared, shared, edge, token, firstTurn: true, owners);
        // Eligible: a Sequence of literal WriteLines ends Finished in its first burst with nothing sent.
        var eligible = ExecutableOf("first-turn-eligible", "first-turn-eligible", Sequence("sequence",
            WriteLine("first", Literal("text", "first line")), WriteLine("second", Literal("text", "second line"))));
        var retracted = ExecutableOf("first-turn-retracted", "first-turn-retracted", Sequence("sequence",
            WriteLine("only", Literal("text", "runs, then its publication is gone"))));
        // Not eligible: terminal output is outside the one shape the shared commit takes.
        var output = ExecutableOf("first-turn-output", "first-turn-output", Sequence("sequence",
            SetOutput("output", "message", Literal("value", "durable admission"))));
        await Kernel.Foundation.Postgres.PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(
            new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(shared).Options,
            Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null, sharedDatabase: false, token);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        var runtime = stores.GetRequiredService<RuntimeDbContext>();
        await runtime.Database.MigrateAsync(token);
        var coordinator = stores.GetRequiredService<IWorkflowActivationCoordinator>();
        foreach (var executable in new[] { eligible, retracted, output })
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
            var bound = EmbeddedTenant.Bind(Scope.Value);
            var reads = await shell.ReadAsync(token);

            // The receipt already carries the committed end of the first burst. A new owner can briefly hold no partition;
            // such a start takes durable admission, so retry until an owner takes one inline.
            WorkflowExecutionStartDispatchView first;
            List<Contract.ActorRef> admittedDurably = [];
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            while (true)
            {
                // A start can lose its owner while several owners still divide the partitions: "outcome unknown".
                first = await StartAsync(eligible, HttpStatusCode.OK, HttpStatusCode.GatewayTimeout);
                if (first.PersistenceOutcome == "Committed") break;
                if (first.WorkflowExecutionId is { } fallback) admittedDurably.Add(new(fallback));
                Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(20), "No owner took an eligible start inline.");
                await Task.Delay(100, token);
            }
            // Starts that fell back to durable admission finish first, so their creator messages are consumed.
            foreach (var fallback in admittedDurably)
                while (await reads.GetAsync(bound, fallback, token) is not { Header.Status: Contract.ActorStatus.Finished })
                    await Task.Delay(50, token);
            Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.Accepted), first.CommandDispatchStatus);
            Assert.Equal("Finished", first.ActorStatus);
            var view = await reads.GetAsync(bound, new(Assert.IsType<string>(first.WorkflowExecutionId)), token);
            Assert.Equal(Contract.ActorStatus.Finished, view?.Header.Status);

            // One transaction wrote the receipt, the birth, the checkpoint and its history, and no pin: the activation's
            // open protection row covers the start (#6350). The starts are
            // sequential, so each commit holds one start and the join finds exactly its rows. The loop runs until every
            // owner committed at least one start.
            var committed = 0;
            var committingOwners = new HashSet<string>(StringComparer.Ordinal);
            started = System.Diagnostics.Stopwatch.GetTimestamp();
            while (committed < 4 * owners || committingOwners.Count < owners)
            {
                Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(30), "Not every owner committed an inline start.");
                // While several owners still divide the partitions, a start can lose its owner mid-turn. That answer is
                // "outcome unknown", and such a start is not counted here.
                var next = await StartAsync(eligible, HttpStatusCode.OK, HttpStatusCode.GatewayTimeout);
                if (next.PersistenceOutcome == "Unknown") continue;
                Assert.Equal("Committed", next.PersistenceOutcome);
                Assert.Equal("Finished", next.ActorStatus);
                Assert.Equal(1, await runtime.Database.SqlQuery<int>($"""
                    SELECT count(*)::integer AS "Value" FROM "FoundationRootBirths" birth
                    JOIN "FoundationRootReceipts" receipt ON receipt."Reference" = birth."Reference" AND receipt."Tenant" = birth."Tenant" AND receipt.xmin = birth.xmin
                    JOIN "Instances" instance ON instance."Id" = birth."Actor" AND instance."Partition" = birth."Partition" AND instance.xmin = birth.xmin
                    JOIN "Journal" journal ON journal."Instance" = birth."Actor" AND journal."Partition" = birth."Partition" AND journal.xmin = birth.xmin
                    WHERE birth."Reference" = {next.WorkflowExecutionId} AND instance."Revision" = 1
                        AND NOT EXISTS (SELECT 1 FROM "RuntimeKernelExecutablePins" pin WHERE pin.xmin = birth.xmin)
                    """).SingleAsync(token));
                // The owner of the start's partition, read right after its commit was acknowledged. It counts as the
                // committing owner only when the partition's epoch is still the one of that read at the end of the loop.
                var holder = await runtime.Database.SqlQuery<string>($"""
                    SELECT partition."Owner" || '@' || partition."Id" || '@' || partition."Epoch" AS "Value" FROM "FoundationRootBirths" birth
                    JOIN "Partitions" partition ON partition."Id" = birth."Partition"
                    WHERE birth."Reference" = {next.WorkflowExecutionId}
                    """).SingleAsync(token);
                if (await StillHeldAsync(holder)) committingOwners.Add(holder[..holder.IndexOf('@')]);
                committed++;
            }
            Assert.Equal(0, await runtime.Database.SqlQueryRaw<int>(
                """SELECT (SELECT count(*) FROM "FoundationPreparedRootStarts")::integer + (SELECT count(*) FROM "Messages")::integer AS "Value" """).SingleAsync(token));

            // A workflow outside the gate takes durable admission: accepted without a committed first turn, then it runs.
            var durable = await StartAsync(output, HttpStatusCode.OK);
            Assert.NotEqual("Committed", durable.PersistenceOutcome);
            var later = new Contract.ActorRef(Assert.IsType<string>(durable.WorkflowExecutionId));
            Contract.ActorView? ended;
            while ((ended = await reads.GetAsync(bound, later, token)) is not { Header.Status: Contract.ActorStatus.Finished })
                await Task.Delay(50, token);
            var written = await Assert.IsAssignableFrom<Contract.IActorTerminalOutputReads>(reads).ReadTerminalOutputAsync(bound, later,
                ended.Header.EndedAt!.Value, includeValues: true, cancellationToken: token);
            using (var document = JsonDocument.Parse(written!.Values!))
                Assert.Equal("durable admission", document.RootElement.GetProperty("message").GetString());

            // The publication is retracted after the burst ran and before the commit locks the slot row: nothing is recorded.
            var births = await BirthsAsync();
            edge.BeforeSlotLock = async () =>
            {
                await using var retraction = await scopes.CreateAsyncScopeAsync(Scope);
                var deactivated = await retraction.ServiceProvider.GetRequiredService<IWorkflowActivationCoordinator>()
                    .DeactivateAsync(new(retracted, "default", WorkflowActivationSource.Publishing, 1), token);
                Assert.True(deactivated.Succeeded, deactivated.Diagnostic);
            };
            await StartAsync(retracted, HttpStatusCode.Conflict);
            Assert.Null(edge.BeforeSlotLock);
            Assert.Equal(births, await BirthsAsync());

            // The owner that refused keeps serving: it has not given up its generation. The next start on it commits.
            // With several owners a start can still lose its owner to a partition move, so that answer is skipped, bounded.
            var serving = 0;
            for (var attempt = 0; serving < 2 * owners; attempt++)
            {
                Assert.True(attempt < 8 * owners, "The owners stopped committing after a refused start.");
                var after = await StartAsync(eligible, HttpStatusCode.OK, HttpStatusCode.GatewayTimeout);
                if (after.PersistenceOutcome == "Unknown" && owners > 1) continue;
                Assert.Equal("Committed", after.PersistenceOutcome);
                serving++;
            }

            async Task<WorkflowExecutionStartDispatchView> StartAsync(WorkflowExecutable executable, params HttpStatusCode[] expected)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{executable.Identity.ArtifactId}/execute")
                    { Content = JsonContent.Create(new { }) };
                request.Headers.Add("X-Fixture-Subject", "accepted");
                using var response = await http.SendAsync(request, token);
                Assert.True(expected.Contains(response.StatusCode), $"Execute returned {response.StatusCode}: {await response.Content.ReadAsStringAsync(token)}");
                return Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            }

            Task<int> BirthsAsync() => runtime.Database.SqlQueryRaw<int>(
                """SELECT count(*)::integer AS "Value" FROM "FoundationRootBirths" """).SingleAsync(token);

            async Task<bool> StillHeldAsync(string holder)
            {
                var parts = holder.Split('@');
                var partition = int.Parse(parts[1]);
                var epoch = long.Parse(parts[2]);
                return await runtime.Database.SqlQuery<int>($"""
                    SELECT count(*)::integer AS "Value" FROM "Partitions"
                    WHERE "Id" = {partition} AND "Epoch" = {epoch} AND "Owner" = {parts[0]}
                    """).SingleAsync(token) == 1;
            }
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    [SkippableFact]
    public async Task PostgreSql_atomic_first_turn_records_a_start_the_shared_commit_does_not_take()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync("atomic_first_turn_recorded", token);
        var shared = database.ConnectionString;
        // The test's gate lets every workflow take the local owner. The wrapper can offer one operation twice.
        var repeat = false;
        Contract.ActorRef? firstOfRepeated = null;
        InlineStartOutcome? secondOfRepeated = null;
        // Or offer one operation several times at once, as concurrent attempts of one keyed Execute reach the owner.
        var copies = 0;
        InlineStartOutcome[]? together = null;
        await using var app = await BuildAtomicHostAsync(shared, shared, null, token, firstTurn: true, eligible: _ => true,
            inlineRoute: route => async (operation, spec, workflow, ct) =>
            {
                if (copies > 0)
                {
                    together = await Task.WhenAll(Enumerable.Range(0, copies).Select(_ => route(operation, spec, workflow, ct).AsTask()));
                    return together.FirstOrDefault(copy => copy.Disposition == InlineStartDisposition.Committed, together[0]);
                }
                var outcome = await route(operation, spec, workflow, ct);
                if (!repeat || outcome.Disposition != InlineStartDisposition.Committed) return outcome;
                firstOfRepeated = outcome.Actor;
                secondOfRepeated = await route(operation, spec, workflow, ct);
                return secondOfRepeated.Value;
            });
        var terminal = ExecutableOf("recorded-terminal", "recorded-terminal", Sequence("sequence",
            WriteLine("only", Literal("text", "terminal first burst"))));
        // Terminal output is outside the one shape the shared commit takes.
        var output = ExecutableOf("recorded-output", "recorded-output", Sequence("sequence",
            SetOutput("output", "message", Literal("value", "recorded by durable admission"))));
        // A first burst that stops at a Delay commits on the owner with the timer it sends.
        var waiting = ExecutableOf("recorded-waiting", "recorded-waiting", Sequence("sequence",
            Node("delay", Types.Delay, [Literal("Duration", "00:00:01", "TimeSpan")])));
        await Kernel.Foundation.Postgres.PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(
            new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(shared).Options,
            Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null, sharedDatabase: false, token);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        var runtime = stores.GetRequiredService<RuntimeDbContext>();
        await runtime.Database.MigrateAsync(token);
        var coordinator = stores.GetRequiredService<IWorkflowActivationCoordinator>();
        foreach (var executable in new[] { terminal, output, waiting })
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
            var bound = EmbeddedTenant.Bind(Scope.Value);
            var reads = await shell.ReadAsync(token);

            // Wait until an owner takes starts inline, so the cases below are known to have run on it.
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            while ((await StartAsync(terminal)).PersistenceOutcome != "Committed")
            {
                Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(20), "No owner took a start inline.");
                await Task.Delay(100, token);
            }

            // The burst ran on the owner and ended with terminal output. The start is not refused: durable admission
            // takes the same operation and the run is recorded once, with its output.
            var births = await BirthsAsync();
            var recorded = await StartAsync(output);
            Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.Accepted), recorded.CommandDispatchStatus);
            Assert.NotEqual("Committed", recorded.PersistenceOutcome);
            var actor = new Contract.ActorRef(Assert.IsType<string>(recorded.WorkflowExecutionId));
            Contract.ActorView? ended;
            while ((ended = await reads.GetAsync(bound, actor, token)) is not { Header.Status: Contract.ActorStatus.Finished })
                await Task.Delay(50, token);
            var written = await Assert.IsAssignableFrom<Contract.IActorTerminalOutputReads>(reads).ReadTerminalOutputAsync(bound, actor,
                ended.Header.EndedAt!.Value, includeValues: true, cancellationToken: token);
            using (var document = JsonDocument.Parse(written!.Values!))
                Assert.Equal("recorded by durable admission", document.RootElement.GetProperty("message").GetString());
            Assert.Equal(births + 1, await BirthsAsync());

            // One operation offered twice: the first commits, the second finds its receipt. That is a refusal of the
            // start, the owner keeps its generation, and durable admission answers with the first run.
            births = await BirthsAsync();
            repeat = true;
            var again = await StartAsync(terminal);
            repeat = false;
            // The wrapper repeats only a start the owner committed. This one was committed: the owner took the previous one.
            Assert.NotNull(firstOfRepeated);
            Assert.Equal(InlineStartDisposition.Refused, secondOfRepeated?.Disposition);
            Assert.Null(secondOfRepeated?.RefusalReason);
            Assert.Equal(firstOfRepeated?.Id, again.WorkflowExecutionId);
            Assert.Equal(births + 1, await BirthsAsync());
            Assert.Equal("Committed", (await StartAsync(terminal)).PersistenceOutcome);

            // One operation offered four times at once. One copy commits and the others are refused without a reason,
            // whether they reach the owner's batch together or after it. Two receipts of one operation in one shared
            // statement would fail the whole batch. The waiting shape sends a timer, so the batch also returns insert
            // sequences, which a refused copy has none of. The concurrent HTTP case below shows durable admission's answer.
            foreach (var shape in new[] { terminal, waiting })
            {
                births = await BirthsAsync();
                copies = 4;
                var raced = await StartAsync(shape);
                copies = 0;
                Assert.NotNull(together);
                var won = Assert.Single(together, copy => copy.Disposition == InlineStartDisposition.Committed);
                Assert.All(together.Where(copy => copy.Disposition != InlineStartDisposition.Committed), copy =>
                {
                    Assert.Equal(InlineStartDisposition.Refused, copy.Disposition);
                    Assert.Null(copy.RefusalReason);
                });
                Assert.Equal("Committed", raced.PersistenceOutcome);
                Assert.Equal(won.Actor?.Id, raced.WorkflowExecutionId);
                Assert.Equal(births + 1, await BirthsAsync());
            }

            births = await BirthsAsync();
            using var keyed = await SendAsync(terminal, new { idempotencyKey = "first-turn-key", inputs = new { value = "first" } });
            Assert.Equal(HttpStatusCode.OK, keyed.StatusCode);
            var keyedReceipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await keyed.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            Assert.Equal("Committed", keyedReceipt.PersistenceOutcome);
            using var duplicate = await SendAsync(terminal, new { idempotencyKey = "first-turn-key", inputs = new { value = "first" } });
            Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
            var duplicateReceipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await duplicate.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.Duplicate), duplicateReceipt.CommandDispatchStatus);
            Assert.Equal(keyedReceipt.WorkflowExecutionId, duplicateReceipt.WorkflowExecutionId);
            using var conflict = await SendAsync(terminal, new { idempotencyKey = "first-turn-key", inputs = new { value = "second" } });
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            var conflictReceipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await conflict.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            Assert.Equal("IdempotencyKeyConflict", conflictReceipt.Reason);
            Assert.Equal(births + 1, await BirthsAsync());

            // Concurrent attempts with one key over HTTP: one run, and every answer names it.
            births = await BirthsAsync();
            var racing = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
            {
                using var response = await SendAsync(terminal, new { idempotencyKey = "first-turn-race", inputs = new { value = "race" } });
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"Execute returned {response.StatusCode}: {await response.Content.ReadAsStringAsync(token)}");
                return Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            }));
            Assert.Single(racing.Select(receipt => receipt.WorkflowExecutionId).Distinct());
            Assert.Single(racing, receipt => receipt.CommandDispatchStatus == nameof(WorkflowExecutionCommandDispatchStatus.Accepted));
            Assert.Equal(births + 1, await BirthsAsync());

            async Task<WorkflowExecutionStartDispatchView> StartAsync(WorkflowExecutable executable)
            {
                using var response = await SendAsync(executable, new { });
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"Execute returned {response.StatusCode}: {await response.Content.ReadAsStringAsync(token)}");
                return Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            }

            async Task<HttpResponseMessage> SendAsync(WorkflowExecutable executable, object body)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{executable.Identity.ArtifactId}/execute")
                    { Content = JsonContent.Create(body) };
                request.Headers.Add("X-Fixture-Subject", "accepted");
                return await http.SendAsync(request, token);
            }

            Task<int> BirthsAsync() => runtime.Database.SqlQueryRaw<int>(
                """SELECT count(*)::integer AS "Value" FROM "FoundationRootBirths" """).SingleAsync(token);
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    [SkippableFact]
    public async Task PostgreSql_atomic_first_turn_keeps_eligible_starts_on_the_owner_in_mixed_bursts()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync("atomic_first_turn_burst", token);
        var shared = database.ConnectionString;
        var edge = new SlotLockEdge();
        await using var app = await BuildAtomicHostAsync(shared, shared, edge, token, firstTurn: true);
        var left = ExecutableOf("burst-left", "burst-left", Sequence("sequence", WriteLine("only", Literal("text", "left"))));
        var right = ExecutableOf("burst-right", "burst-right", Sequence("sequence", WriteLine("only", Literal("text", "right"))));
        // Not eligible: its turns reach the owner through durable admission and share commit batches with the starts above.
        var durable = ExecutableOf("burst-durable", "burst-durable", Sequence("sequence",
            SetOutput("output", "message", Literal("value", "ordinary turn"))));
        // Two partitions, so the ordinary turns and the shared starts of one batch meet in the same partition's journal.
        var kernel = new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(shared).Options;
        // The partition count is fixed at creation, so the store is created here with the same two steps the shipped
        // install runs. The shell then finds an established store and only verifies it.
        var store = new Kernel.EntityFramework.EfStore(() => Kernel.Foundation.Postgres.PostgresPreviewHosting.CreateFailedDeliveryRecoveryContext(
            kernel, Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null), postgres: true);
        await store.CreateAsync(2);
        await store.InstallPreviewRootSchemaAsync(token);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        var runtime = stores.GetRequiredService<RuntimeDbContext>();
        await runtime.Database.MigrateAsync(token);
        var coordinator = stores.GetRequiredService<IWorkflowActivationCoordinator>();
        foreach (var executable in new[] { left, right, durable })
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
            var bound = EmbeddedTenant.Bind(Scope.Value);
            var reads = await shell.ReadAsync(token);

            // Both definitions commit inline once, one after the other: the owner holds partitions and each scope's
            // retention counter exists before the burst.
            foreach (var executable in new[] { left, right })
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                while ((await StartAsync(executable)).PersistenceOutcome != "Committed")
                {
                    Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(20), "No owner took a start inline.");
                    await Task.Delay(100, token);
                }
            }

            Assert.Equal(2, await runtime.Database.SqlQueryRaw<int>("""SELECT count(*)::integer AS "Value" FROM "Partitions" """).SingleAsync(token));

            // Eligible starts of both definitions arrive at a steady pace, whether or not earlier ones were answered, so
            // some are always queued on the owner when it begins its next batch. Meanwhile durable starts are admitted
            // in rounds. The owner finds a round at its next poll: one batch marks their messages as seen and the next
            // holds their turns, each together with the eligible starts queued by then. The test does not see the
            // owner's batches, so no assertion below proves that a batch held both. What it asserts is the outcome
            // that such batches must not break: every eligible start answers Committed, and every round of durable
            // starts finishes while the stream runs. That the stream does form such batches was shown when the test
            // was written, by breaking the stepwise commit in five ways (recorded on the pull request): each turned
            // this test red.
            var births = await BirthsAsync();
            var streaming = true;
            List<Task<WorkflowExecutionStartDispatchView>> sent = [];
            var stream = Task.Run(async () =>
            {
                for (var index = 0; Volatile.Read(ref streaming); index++)
                {
                    sent.Add(StartAsync(index % 2 == 0 ? left : right));
                    await Task.Delay(10, token);
                }
            });
            List<string> durableRuns = [];
            try
            {
                for (var round = 0; round < 6; round++)
                {
                    var admitted = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => StartAsync(durable)));
                    var admittedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    Assert.All(admitted, receipt => Assert.Null(receipt.PersistenceOutcome));
                    var pending = admitted.Select(receipt => Assert.IsType<string>(receipt.WorkflowExecutionId)).ToHashSet(StringComparer.Ordinal);
                    durableRuns.AddRange(pending);
                    while (pending.Count > 0)
                    {
                        foreach (var reference in pending.ToArray())
                            if (await reads.GetAsync(bound, new(reference), token) is { Header.Status: Contract.ActorStatus.Finished })
                                pending.Remove(reference);
                        Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(admittedAt) < TimeSpan.FromSeconds(30),
                            "A round of durable starts did not finish while eligible starts kept arriving.");
                        await Task.Delay(20, token);
                    }
                }
            }
            finally { Volatile.Write(ref streaming, false); }
            await stream;
            var eligible = await Task.WhenAll(sent);
            Assert.Equal(births + durableRuns.Count + eligible.Length, await BirthsAsync());

            // Every eligible start committed on the owner, whatever else its batch held.
            Assert.All(eligible, receipt => Assert.Equal("Committed", receipt.PersistenceOutcome));

            // Each of them was written by one transaction: checkpoint and birth share it, with no pin (the activation's
            // protection row covers them, #6350).
            var committed = eligible.Select(receipt => receipt.WorkflowExecutionId!).ToArray();
            Assert.Equal(committed.Length, await runtime.Database.SqlQuery<int>($"""
                SELECT count(*)::integer AS "Value" FROM "FoundationRootBirths" birth
                JOIN "Instances" instance ON instance."Id" = birth."Actor" AND instance."Partition" = birth."Partition" AND instance.xmin = birth.xmin
                WHERE birth."Reference" = ANY({committed})
                    AND NOT EXISTS (SELECT 1 FROM "RuntimeKernelExecutablePins" pin WHERE pin.xmin = birth.xmin)
                """).SingleAsync(token));
            // The two kinds of work alternated on the owner: in some partition the journal row just before a shared
            // start's row belongs to one of the durable runs and was written by another transaction.
            Assert.True(await runtime.Database.SqlQuery<bool>($"""
                SELECT EXISTS (
                    SELECT 1 FROM "Journal" shared JOIN "FoundationRootBirths" birth ON birth."Actor" = shared."Instance" AND birth."Partition" = shared."Partition"
                    JOIN "Journal" other ON other."Partition" = shared."Partition" AND other."Position" = shared."Position" - 1
                    WHERE birth."Reference" = ANY({committed}) AND other.xmin <> shared.xmin
                        AND EXISTS (SELECT 1 FROM "FoundationRootBirths" first WHERE first."Actor" = other."Instance"
                            AND first."Partition" = other."Partition" AND first."Reference" = ANY({durableRuns}))) AS "Value"
                """).SingleAsync(token));
            // A shared commit may hold starts of both definitions: the Runtime protection locks each publication's rows
            // in the one transaction (#6350). Whether a batch held both here depends on timing.

            // One publication is retracted while a burst of both is queued on the owner. Every start of the retracted
            // one answers 409, and every start of the other one commits on the owner: a step of both publications that
            // the retraction refuses tries again with one step per publication. Which steps the owner had refused and
            // which starts were turned away before they reached it depends on timing.
            births = await BirthsAsync();
            edge.BeforeSlotLock = async () =>
            {
                await using var retraction = await scopes.CreateAsyncScopeAsync(Scope);
                var deactivated = await retraction.ServiceProvider.GetRequiredService<IWorkflowActivationCoordinator>()
                    .DeactivateAsync(new(left, "default", WorkflowActivationSource.Publishing, 1), token);
                Assert.True(deactivated.Succeeded, deactivated.Diagnostic);
            };
            var contested = Enumerable.Range(0, 40).Select(index => index % 2 == 0 ? left : right).ToArray();
            var answers = await Task.WhenAll(contested.Select(executable => SendAsync(executable)));
            Assert.Null(edge.BeforeSlotLock);
            for (var index = 0; index < contested.Length; index++)
            {
                var (status, receipt) = answers[index];
                if (ReferenceEquals(contested[index], left))
                {
                    Assert.Equal(HttpStatusCode.Conflict, status);
                    continue;
                }
                Assert.Equal(HttpStatusCode.OK, status);
                Assert.Equal("Committed", receipt.PersistenceOutcome);
            }
            Assert.Equal(births + 20, await BirthsAsync());

            // No start is pending now. A durable start admitted after the refused ones runs to its end, so nothing
            // those starts left on the owner stands in the way of its load.
            var afterwards = Assert.IsType<string>((await StartAsync(durable)).WorkflowExecutionId);
            while (await reads.GetAsync(bound, new(afterwards), token) is not { Header.Status: Contract.ActorStatus.Finished })
                await Task.Delay(50, token);

            async Task<WorkflowExecutionStartDispatchView> StartAsync(WorkflowExecutable executable)
            {
                var (status, receipt) = await SendAsync(executable);
                Assert.True(status == HttpStatusCode.OK, $"Execute returned {status} for {executable.Identity.ArtifactId}.");
                return receipt;
            }

            async Task<(HttpStatusCode Status, WorkflowExecutionStartDispatchView Receipt)> SendAsync(WorkflowExecutable executable)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{executable.Identity.ArtifactId}/execute")
                    { Content = JsonContent.Create(new { }) };
                request.Headers.Add("X-Fixture-Subject", "accepted");
                using var response = await http.SendAsync(request, token);
                return (response.StatusCode, Assert.IsType<WorkflowExecutionStartDispatchView>(
                    await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token)));
            }

            Task<int> BirthsAsync() => runtime.Database.SqlQueryRaw<int>(
                """SELECT count(*)::integer AS "Value" FROM "FoundationRootBirths" """).SingleAsync(token);
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    [SkippableFact]
    public async Task PostgreSql_atomic_first_turn_takes_a_parallel_and_commits_a_wait_with_its_timer()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync("atomic_first_turn_gate", token);
        var shared = database.ConnectionString;
        // The product gate decides. The test records what it admits and what the owner answers.
        var admittedByProductGate = new System.Collections.Concurrent.ConcurrentBag<string>();
        var ownerOutcomes = new System.Collections.Concurrent.ConcurrentBag<(string Definition, InlineStartDisposition Disposition)>();
        await using var app = await BuildAtomicHostAsync(shared, shared, null, token, firstTurn: true, eligible: workflow =>
        {
            var admitted = KernelPublishedRunDispatcher.IsOwnerFirstBurst(workflow);
            if (admitted) admittedByProductGate.Add(workflow.Definition);
            return admitted;
        }, inlineRoute: route => async (operation, spec, workflow, ct) =>
        {
            var outcome = await route(operation, spec, workflow, ct);
            ownerOutcomes.Add((workflow.Definition, outcome.Disposition));
            return outcome;
        });
        var parallel = ExecutableOf("gate-parallel", "gate-parallel", Node("fork", Types.Parallel,
            structure: Structure("elsa.parallel.structure", new
            {
                branches = new[] { new { name = "left", activity = "l" }, new { name = "right", activity = "r" } }
            }),
            slots: [Slot("Parallel.Branch[left]", WriteLine("l", Literal("text", "left branch"))),
                Slot("Parallel.Branch[right]", WriteLine("r", Literal("text", "right branch")))]));
        var waiting = ExecutableOf("gate-waiting", "gate-waiting", Sequence("sequence",
            Node("delay", Types.Delay, [Literal("Duration", "00:00:05", "TimeSpan")])));
        // Two branches that each arm a timer: the gate admits the shape, the shared commit takes one timer only.
        var twice = ExecutableOf("gate-two-timers", "gate-two-timers", Node("fork", Types.Parallel,
            structure: Structure("elsa.parallel.structure", new
            {
                branches = new[] { new { name = "left", activity = "l" }, new { name = "right", activity = "r" } }
            }),
            slots: [Slot("Parallel.Branch[left]", Node("l", Types.Delay, [Literal("Duration", "00:00:03", "TimeSpan")])),
                Slot("Parallel.Branch[right]", Node("r", Types.Delay, [Literal("Duration", "00:00:03", "TimeSpan")]))]));
        await Kernel.Foundation.Postgres.PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(
            new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(shared).Options,
            Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null, sharedDatabase: false, token);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        var runtime = stores.GetRequiredService<RuntimeDbContext>();
        await runtime.Database.MigrateAsync(token);
        var coordinator = stores.GetRequiredService<IWorkflowActivationCoordinator>();
        foreach (var executable in new[] { parallel, waiting, twice })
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
            var bound = EmbeddedTenant.Bind(Scope.Value);
            var reads = await shell.ReadAsync(token);

            // A Parallel of WriteLines passes the product gate and its first burst commits on the owner: Finished at
            // revision 1, written with its birth.
            WorkflowExecutionStartDispatchView forked;
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            while ((forked = await StartAsync(parallel)).PersistenceOutcome != "Committed")
            {
                Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(20), "No owner took the Parallel inline.");
                await Task.Delay(100, token);
            }
            Assert.Contains(admittedByProductGate, definition => definition == parallel.Identity.DefinitionId);
            Assert.Equal("Finished", forked.ActorStatus);
            Assert.Equal(1, await runtime.Database.SqlQuery<int>($"""
                SELECT count(*)::integer AS "Value" FROM "FoundationRootBirths" birth
                JOIN "Instances" instance ON instance."Id" = birth."Actor" AND instance."Partition" = birth."Partition" AND instance.xmin = birth.xmin
                WHERE birth."Reference" = {forked.WorkflowExecutionId} AND instance."Revision" = 1
                """).SingleAsync(token));

            // A first burst that stops at one Delay commits on the owner. Execute answers long before the 5 seconds are
            // over. The timer row the test then reads was written by the transaction that wrote the birth, the waiting
            // checkpoint and the history row (no pin: the protection row covers it), and Execute answers after that transaction, so the row was there
            // before the answer.
            var asked = System.Diagnostics.Stopwatch.GetTimestamp();
            var delayed = await StartAsync(waiting);
            var answered = System.Diagnostics.Stopwatch.GetElapsedTime(asked);
            Assert.Contains(admittedByProductGate, definition => definition == waiting.Identity.DefinitionId);
            Assert.Equal([InlineStartDisposition.Committed], ownerOutcomes.Where(item => item.Definition == waiting.Identity.DefinitionId).Select(item => item.Disposition));
            Assert.True(answered < TimeSpan.FromSeconds(2.5), $"Execute was held for {answered.TotalMilliseconds:F0} ms.");
            Assert.Equal("Committed", delayed.PersistenceOutcome);
            Assert.Equal("Running", delayed.ActorStatus);
            var actor = new Contract.ActorRef(Assert.IsType<string>(delayed.WorkflowExecutionId));
            Assert.Equal(1, await runtime.Database.SqlQuery<int>($"""
                SELECT count(*)::integer AS "Value" FROM "FoundationRootBirths" birth
                JOIN "Instances" instance ON instance."Id" = birth."Actor" AND instance."Partition" = birth."Partition" AND instance.xmin = birth.xmin
                JOIN "Messages" timer ON timer."Target" = birth."Actor" AND timer."Partition" = birth."Partition" AND timer.xmin = birth.xmin
                JOIN "Journal" history ON history."Instance" = birth."Actor" AND history."Partition" = birth."Partition" AND history.xmin = birth.xmin
                WHERE birth."Reference" = {actor.Id} AND instance."Revision" = 1 AND instance."FoundationTerminalRevision" IS NULL
                    AND timer."Due" > 0 AND timer."Sender" = birth."Actor" AND timer."Seen" > 0
                    AND NOT EXISTS (SELECT 1 FROM "RuntimeKernelExecutablePins" pin WHERE pin.xmin = birth.xmin)
                """).SingleAsync(token));
            Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(asked) < TimeSpan.FromSeconds(5), "The test read the timer row too late to tell.");
            while (await reads.GetAsync(bound, actor, token) is not { Header.Status: Contract.ActorStatus.Finished })
                await Task.Delay(50, token);
            Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(asked) >= TimeSpan.FromSeconds(5));
            // The timer was applied once: one more history row, revision 2, and no timer row left.
            Assert.Equal("2,2,0", await runtime.Database.SqlQuery<string>($"""
                SELECT (SELECT count(*) FROM "Journal" history WHERE history."Instance" = birth."Actor" AND history."Partition" = birth."Partition")::text
                    || ',' || (SELECT instance."Revision" FROM "Instances" instance WHERE instance."Id" = birth."Actor" AND instance."Partition" = birth."Partition")::text
                    || ',' || (SELECT count(*) FROM "Messages" timer WHERE timer."Target" = birth."Actor" AND timer."Partition" = birth."Partition")::text AS "Value"
                FROM "FoundationRootBirths" birth WHERE birth."Reference" = {actor.Id}
                """).SingleAsync(token));

            // A start whose burst does not end in a form the shared commit takes is not kept in memory, although its
            // 3 second wait is shorter than the owner's in-memory limit. The owner refuses it, Execute answers at once
            // from durable admission, and its timers are rows in the store before the run finishes.
            asked = System.Diagnostics.Stopwatch.GetTimestamp();
            var forkedWait = await StartAsync(twice);
            answered = System.Diagnostics.Stopwatch.GetElapsedTime(asked);
            Assert.Contains(admittedByProductGate, definition => definition == twice.Identity.DefinitionId);
            // The owner ran the burst and refused it: it was not unavailable, and it did not hold the start.
            Assert.Equal([InlineStartDisposition.Refused], ownerOutcomes.Where(item => item.Definition == twice.Identity.DefinitionId).Select(item => item.Disposition));
            Assert.True(answered < TimeSpan.FromSeconds(2.5), $"Execute was held for {answered.TotalMilliseconds:F0} ms.");
            Assert.Null(forkedWait.PersistenceOutcome);
            actor = new Contract.ActorRef(Assert.IsType<string>(forkedWait.WorkflowExecutionId));
            int timers;
            while ((timers = await runtime.Database.SqlQuery<int>($"""
                SELECT count(*)::integer AS "Value" FROM "Messages" message
                JOIN "FoundationRootBirths" birth ON birth."Actor" = message."Target" AND birth."Partition" = message."Partition"
                WHERE birth."Reference" = {actor.Id} AND message."Due" > 0
                """).SingleAsync(token)) == 0)
            {
                // The rows exist from the first turn's commit until the timers fire, 3 seconds later. A test that sees the
                // run finished without having seen them cannot tell whether the timers were durable, so it fails.
                Assert.False((await reads.GetAsync(bound, actor, token))?.Header.Status == Contract.ActorStatus.Finished,
                    "The run finished before the test saw its timer rows.");
                await Task.Delay(25, token);
            }
            Assert.Equal(2, timers);
            while (await reads.GetAsync(bound, actor, token) is not { Header.Status: Contract.ActorStatus.Finished })
                await Task.Delay(50, token);
            Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(asked) >= TimeSpan.FromSeconds(3));

            async Task<WorkflowExecutionStartDispatchView> StartAsync(WorkflowExecutable executable)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{executable.Identity.ArtifactId}/execute")
                    { Content = JsonContent.Create(new { }) };
                request.Headers.Add("X-Fixture-Subject", "accepted");
                using var response = await http.SendAsync(request, token);
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"Execute returned {response.StatusCode}: {await response.Content.ReadAsStringAsync(token)}");
                return Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            }
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    [SkippableFact]
    public async Task PostgreSql_atomic_first_turn_wait_is_applied_once_after_its_owner_is_killed()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync("atomic_first_turn_crash", token);
        var shared = database.ConnectionString;
        var waiting = ExecutableOf("crash-waiting", "crash-waiting", Sequence("sequence",
            Node("delay", Types.Delay, [Literal("Duration", "00:00:04", "TimeSpan")])));
        await Kernel.Foundation.Postgres.PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(
            new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(shared).Options,
            Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null, sharedDatabase: false, token);
        var bound = EmbeddedTenant.Bind(Scope.Value);
        string reference;
        long epoch, leaseUntil;

        // The first host commits the waiting start and its stop is cancelled at once, which is a kill: it gives nothing
        // up. It is not disposed until the test ends, so nothing it does later can release the partition either.
        await using var first = await BuildAtomicHostAsync(shared, shared, null, token, firstTurn: true);
        {
            var scopes = first.Services.GetRequiredService<IServiceScopeFactory>();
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

            var shell = first.Services.GetRequiredService<KernelShellRuntime>();
            await shell.StartAsync(token);
            await first.StartAsync(token);
            var address = Assert.Single(first.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
            using var http = new HttpClient { BaseAddress = new(address) };
            WorkflowExecutionStartDispatchView receipt;
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            while (true)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{id.ArtifactId}/execute")
                    { Content = JsonContent.Create(new { }) };
                request.Headers.Add("X-Fixture-Subject", "accepted");
                using var response = await http.SendAsync(request, token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
                if (receipt.PersistenceOutcome == "Committed") break;
                // Until the owner holds a partition the start goes to durable admission. Wait for that run and try again.
                Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(30), "No owner took the waiting start inline.");
                await Task.Delay(200, token);
            }
            Assert.Equal("Running", receipt.ActorStatus);
            reference = Assert.IsType<string>(receipt.WorkflowExecutionId);
            epoch = await runtime.Database.SqlQuery<long>($"""
                SELECT partition."Epoch" AS "Value" FROM "Partitions" partition
                JOIN "FoundationRootBirths" birth ON birth."Partition" = partition."Id" WHERE birth."Reference" = {reference}
                """).SingleAsync(token);

            using var kill = new CancellationTokenSource();
            kill.Cancel();
            try { await shell.StopAsync(kill.Token); }
            catch (OperationCanceledException) { }
            // Killed, not stood down: the partition still names the dead owner at the same epoch with a lease that has
            // not run out, the run has not moved, and its timer row is in the store.
            leaseUntil = await runtime.Database.SqlQuery<long>($"""
                SELECT coalesce(max(node."LeaseUntil"), 0) AS "Value" FROM "FoundationRootBirths" birth
                JOIN "Partitions" partition ON partition."Id" = birth."Partition" AND partition."Epoch" = {epoch}
                JOIN "Nodes" node ON node."Id" = partition."Owner"
                JOIN "Instances" instance ON instance."Id" = birth."Actor" AND instance."Partition" = birth."Partition" AND instance."Revision" = 1
                JOIN "Messages" timer ON timer."Target" = birth."Actor" AND timer."Partition" = birth."Partition" AND timer."Due" > 0
                WHERE birth."Reference" = {reference}
                    AND node."LeaseUntil" > floor(extract(epoch FROM clock_timestamp()) * 1000)::bigint
                """).SingleAsync(token);
            Assert.True(leaseUntil > 0, "The first host gave the partition up or its lease had run out.");
        }

        // A second host takes the partition at a higher epoch once the lease has run out. By then the timer is overdue.
        await using var second = await BuildAtomicHostAsync(shared, shared, null, token, firstTurn: true);
        var successor = second.Services.GetRequiredService<KernelShellRuntime>();
        await successor.StartAsync(token);
        try
        {
            var reads = await successor.ReadAsync(token);
            await using var check = await second.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
            var runtime = check.ServiceProvider.GetRequiredService<RuntimeDbContext>();
            // Until the dead owner's lease has run out on the database clock, the partition keeps its epoch and the
            // run does not move: the successor waits for the lease.
            while (await reads.GetAsync(bound, new(reference), token) is not { Header.Status: Contract.ActorStatus.Finished })
            {
                Assert.False(await runtime.Database.SqlQuery<bool>($"""
                    SELECT (partition."Epoch" > {epoch} AND floor(extract(epoch FROM clock_timestamp()) * 1000)::bigint < {leaseUntil}) AS "Value"
                    FROM "Partitions" partition JOIN "FoundationRootBirths" birth ON birth."Partition" = partition."Id"
                    WHERE birth."Reference" = {reference}
                    """).SingleAsync(token), "The partition changed owner before the dead owner's lease ran out.");
                await Task.Delay(100, token);
            }
            // The run's own end time, taken from the database clock in its last commit, is not before that lease ran out.
            Assert.True(await runtime.Database.SqlQuery<bool>($"""
                SELECT instance."FoundationTerminalAt" >= {leaseUntil} AS "Value" FROM "Instances" instance
                JOIN "FoundationRootBirths" birth ON birth."Actor" = instance."Id" AND birth."Partition" = instance."Partition"
                WHERE birth."Reference" = {reference}
                """).SingleAsync(token), "The run finished before the dead owner's lease ran out.");
            // Applied once by the new owner: a higher epoch, one more history row, revision 2, and no timer row left.
            Assert.Equal("2,2,0,true", await runtime.Database.SqlQuery<string>($"""
                SELECT (SELECT count(*) FROM "Journal" history WHERE history."Instance" = birth."Actor" AND history."Partition" = birth."Partition")::text
                    || ',' || (SELECT instance."Revision" FROM "Instances" instance WHERE instance."Id" = birth."Actor" AND instance."Partition" = birth."Partition")::text
                    || ',' || (SELECT count(*) FROM "Messages" timer WHERE timer."Target" = birth."Actor" AND timer."Partition" = birth."Partition")::text
                    || ',' || (SELECT partition."Epoch" > {epoch} FROM "Partitions" partition WHERE partition."Id" = birth."Partition")::text AS "Value"
                FROM "FoundationRootBirths" birth WHERE birth."Reference" = {reference}
                """).SingleAsync(token));
        }
        finally { await successor.StopAsync(CancellationToken.None); }
    }

    [SkippableFact]
    public async Task PostgreSql_atomic_first_turn_keeps_waiting_starts_on_the_owner_while_their_timers_fire()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync("atomic_first_turn_waits", token);
        var shared = database.ConnectionString;
        await using var app = await BuildAtomicHostAsync(shared, shared, null, token, firstTurn: true);
        var waiting = ExecutableOf("stream-waiting", "stream-waiting", Sequence("sequence",
            WriteLine("before", Literal("text", "before")), Node("delay", Types.Delay, [Literal("Duration", "00:00:00.300", "TimeSpan")]),
            WriteLine("after", Literal("text", "after"))));
        await Kernel.Foundation.Postgres.PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(
            new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(shared).Options,
            Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null, sharedDatabase: false, token);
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
            var bound = EmbeddedTenant.Bind(Scope.Value);
            var reads = await shell.ReadAsync(token);
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            while ((await StartAsync()).PersistenceOutcome != "Committed")
            {
                Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(20), "No owner took a waiting start inline.");
                await Task.Delay(100, token);
            }

            // Waiting starts arrive every 10 ms for three seconds, and after 300 ms the timers of earlier starts fire.
            // The test does not see the owner's batches, so no assertion proves that one held continuation turns next
            // to new starts. What it asserts is the outcome such batches must not break: every start answers Committed
            // and every timer is applied once. That the stream forms such batches was shown when the test was written:
            // with the per-actor insert sequences of the stepwise commit removed, this test does not finish.
            List<Task<WorkflowExecutionStartDispatchView>> sent = [];
            for (var index = 0; index < 300; index++)
            {
                sent.Add(StartAsync());
                await Task.Delay(10, token);
            }
            var receipts = await Task.WhenAll(sent);
            Assert.All(receipts, receipt => Assert.Equal("Committed", receipt.PersistenceOutcome));
            var references = receipts.Select(receipt => Assert.IsType<string>(receipt.WorkflowExecutionId)).ToArray();
            var pending = references.ToHashSet(StringComparer.Ordinal);
            while (pending.Count > 0)
            {
                foreach (var reference in pending.ToArray())
                    if (await reads.GetAsync(bound, new(reference), token) is { Header.Status: Contract.ActorStatus.Finished })
                        pending.Remove(reference);
                await Task.Delay(50, token);
            }
            // Every timer was applied once: two history rows and revision 2 for each run, and no timer row left.
            Assert.Equal($"{references.Length},{references.Length * 2},0", await runtime.Database.SqlQuery<string>($"""
                SELECT (SELECT count(*) FROM "Instances" instance JOIN "FoundationRootBirths" birth
                        ON birth."Actor" = instance."Id" AND birth."Partition" = instance."Partition"
                        WHERE birth."Reference" = ANY({references}) AND instance."Revision" = 2)::text
                    || ',' || (SELECT count(*) FROM "Journal" history JOIN "FoundationRootBirths" birth
                        ON birth."Actor" = history."Instance" AND birth."Partition" = history."Partition"
                        WHERE birth."Reference" = ANY({references}))::text
                    || ',' || (SELECT count(*) FROM "Messages" timer JOIN "FoundationRootBirths" birth
                        ON birth."Actor" = timer."Target" AND birth."Partition" = timer."Partition"
                        WHERE birth."Reference" = ANY({references}))::text AS "Value"
                """).SingleAsync(token));

            async Task<WorkflowExecutionStartDispatchView> StartAsync()
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{id.ArtifactId}/execute")
                    { Content = JsonContent.Create(new { }) };
                request.Headers.Add("X-Fixture-Subject", "accepted");
                using var response = await http.SendAsync(request, token);
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"Execute returned {response.StatusCode}.");
                return Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            }
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    // A Worker keeps an actor in memory while it runs or waits, and a bounded number of the ones that ended last
    // (WorkerOptions.MaxEndedInstances). So a host's memory follows the runs in flight, not the runs it has ever owned.
    // Measured configuration: one-transaction admission and first turn, four local owners, the three shapes of the mixed
    // load (sequential, fan-out, timer), started at a constant rate whether or not earlier starts were answered.
    [SkippableFact]
    public async Task PostgreSql_atomic_first_turn_owners_release_ended_actors()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync("release_ended", token);
        var shared = database.ConnectionString;
        await using var app = await BuildAtomicHostAsync(shared, shared, null, token, firstTurn: true, owners: 4);
        var sequential = ExecutableOf("soak-sequential", "soak-sequential", Sequence("sequence",
            WriteLine("first", Literal("text", "first line")), WriteLine("second", Literal("text", "second line"))));
        var fanOut = ExecutableOf("soak-fan-out", "soak-fan-out", Node("fork", Types.Parallel,
            structure: Structure("elsa.parallel.structure", new
            {
                branches = new[] { new { name = "left", activity = "l" }, new { name = "right", activity = "r" } }
            }),
            slots: [Slot("Parallel.Branch[left]", WriteLine("l", Literal("text", "left branch"))),
                Slot("Parallel.Branch[right]", WriteLine("r", Literal("text", "right branch")))]));
        var timer = ExecutableOf("soak-timer", "soak-timer", Sequence("sequence",
            WriteLine("before", Literal("text", "before")), Node("delay", Types.Delay, [Literal("Duration", "00:00:00.050", "TimeSpan")]),
            WriteLine("after", Literal("text", "after"))));
        await Kernel.Foundation.Postgres.PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(
            new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(shared).Options,
            Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null, sharedDatabase: false, token);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        await stores.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
        var coordinator = stores.GetRequiredService<IWorkflowActivationCoordinator>();
        foreach (var executable in new[] { sequential, fanOut, timer })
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
            var bound = EmbeddedTenant.Bind(Scope.Value);
            var reads = await shell.ReadAsync(token);

            // Sample what the owners keep in memory while the starts run.
            var most = 0;
            using var sampling = CancellationTokenSource.CreateLinkedTokenSource(token);
            var sampler = Task.Run(async () =>
            {
                while (!sampling.IsCancellationRequested)
                {
                    Volatile.Write(ref most, Math.Max(Volatile.Read(ref most), shell.ResidentActors));
                    try { await Task.Delay(25, sampling.Token); } catch (OperationCanceledException) { }
                }
            }, CancellationToken.None);

            const int runs = 3000;
            var executables = new[] { sequential, fanOut, timer };
            var references = new string[runs];
            var answers = new Task[runs];
            var interval = TimeSpan.FromMilliseconds(8);
            var unknown = 0;
            var pace = System.Diagnostics.Stopwatch.StartNew();
            for (var index = 0; index < runs; index++)
            {
                var due = interval * index;
                if (pace.Elapsed < due) await Task.Delay(due - pace.Elapsed, token);
                var at = index;
                answers[index] = Task.Run(async () =>
                {
                    var artifact = executables[at % executables.Length].Identity.ArtifactId;
                    using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{artifact}/execute")
                        { Content = JsonContent.Create(new { }) };
                    request.Headers.Add("X-Fixture-Subject", "accepted");
                    using var response = await http.SendAsync(request, token);
                    // While the four owners divide the partitions, a start can lose its owner: outcome unknown.
                    if (response.StatusCode == HttpStatusCode.GatewayTimeout)
                    {
                        Interlocked.Increment(ref unknown);
                        return;
                    }
                    Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Accepted, $"start {at}: {response.StatusCode}");
                    var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(
                        await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
                    references[at] = Assert.IsType<string>(receipt.WorkflowExecutionId);
                }, CancellationToken.None);
            }
            await Task.WhenAll(answers);

            // Every run ends: the last timer runs are the latest to.
            Assert.True(unknown <= runs / 20, $"{unknown} of {runs} starts answered outcome unknown");
            foreach (var reference in references.Where((reference, index) => index % 3 == 2 && reference is not null).TakeLast(20))
            {
                Contract.ActorView? view;
                while ((view = await reads.GetAsync(bound, new(reference), token)) is not { Header.Status: not Contract.ActorStatus.Running })
                    await Task.Delay(20, token);
                Assert.Equal(Contract.ActorStatus.Finished, view.Header.Status);
            }
            // Each owner keeps at most the ended ones of its bound once its next pass has run.
            var kept = 4 * new Kernel.Durable.WorkerOptions().MaxEndedInstances;
            var settled = System.Diagnostics.Stopwatch.StartNew();
            // A few more can be in flight at a given moment: an ended actor whose final row is being reloaded is not yet
            // counted as kept.
            var slack = 32;
            while (shell.ResidentActors > kept + slack && settled.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(50, token);
            var after = shell.ResidentActors;
            await sampling.CancelAsync();
            await sampler;
            var during = Volatile.Read(ref most);

            // The owners took the starts: their memory was observed. In flight at once besides the ended ones kept: the
            // requests not yet answered and the timer runs waiting their 50 ms, a few hundred at most. Without a bound
            // every run the owners had admitted stayed resident.
            Assert.True(during > 50, $"{during} actors resident at most: the owners' memory was not observed");
            Assert.True(during <= kept + 500, $"{during} actors resident at most during {runs} runs (ended ones kept: {kept})");
            Assert.True(after <= kept + slack, $"{after} actors still resident after {runs} runs ended (at most {during} during)");
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    // A statement that PostgreSQL plans on every call can spend more on planning than on running. This diagnostic counts
    // plans against calls for the kernel's hot statements. It needs a server that counts plans and is skipped anywhere
    // else, which includes hosted CI: run it by hand against a PostgreSQL started with
    // shared_preload_libraries = 'pg_stat_statements' and pg_stat_statements.track_planning = on, after
    // CREATE EXTENSION pg_stat_statements in the database that KERNEL_EXECUTE_SHARED_POSTGRES names.
    //
    //
    // The host's connection string asks for prepared statements, as the KernelHosting README tells a host to do. Without
    // that nothing is prepared and every statement is planned on every call, whatever the kernel does.
    [SkippableFact]
    public async Task PostgreSql_hot_kernel_statements_are_planned_once_per_connection()
    {
        var maintenance = Environment.GetEnvironmentVariable(SharedDatabase);
        Skip.If(string.IsNullOrWhiteSpace(maintenance), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        var token = deadline.Token;
        await using var statistics = new Npgsql.NpgsqlConnection(maintenance);
        await statistics.OpenAsync(token);
        Skip.IfNot(await ScalarAsync<bool>("""
            SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_stat_statements')
                AND coalesce(current_setting('pg_stat_statements.track_planning', true), 'off') = 'on'
            """), "Requires a PostgreSQL started with shared_preload_libraries = 'pg_stat_statements' and " +
            "pg_stat_statements.track_planning = on, and CREATE EXTENSION pg_stat_statements in the database that " +
            SharedDatabase + " names.");

        await using var database = await SharedPostgresDatabase.CreateAsync("plan_reuse", token);
        var shared = new Npgsql.NpgsqlConnectionStringBuilder(database.ConnectionString)
            { MaxAutoPrepare = 256, AutoPrepareMinUsages = 3 };
        await using var app = await BuildAtomicHostAsync(shared.ConnectionString, shared.ConnectionString, null, token, firstTurn: true);
        var waiting = ExecutableOf("plan-waiting", "plan-waiting", Sequence("sequence",
            WriteLine("before", Literal("text", "before")), Node("delay", Types.Delay, [Literal("Duration", "00:00:00.050", "TimeSpan")]),
            WriteLine("after", Literal("text", "after"))));
        await Kernel.Foundation.Postgres.PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(
            new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(shared.ConnectionString).Options,
            Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null, sharedDatabase: false, token);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        await stores.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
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
            var bound = EmbeddedTenant.Bind(Scope.Value);
            var reads = await shell.ReadAsync(token);

            // Warm up, one run at a time, so every pooled connection has prepared what it sends. One run at a time is
            // also the case that showed the cost: a batch of one start carries arrays of one element.
            for (var warm = 0; warm < 60; warm++) await RunAsync();
            await ScalarAsync<object?>($"SELECT pg_stat_statements_reset(0, (SELECT oid FROM pg_database WHERE datname = '{shared.Database}'), 0)");
            var measuring = System.Diagnostics.Stopwatch.StartNew();
            for (var measured = 0; measured < 100; measured++) await RunAsync();

            // The three statements of the first turn's shared commit, the continuation's load, its lock and its
            // combined bind.
            string[] hot =
            [
                "WITH wanted AS MATERIALIZED (SELECT * FROM unnest($1::text[], $2::text[], $3::text[], $4::integer[], $5::text[]%",
                "WITH wanted AS MATERIALIZED (SELECT * FROM unnest($1::integer[]%",
                "WITH wanted AS MATERIALIZED (SELECT * FROM unnest($1::text[], $2::text[], $3::text[], $4::integer[], $5::bigint[]%",
                "SELECT b.\"Tenant\", b.\"Reference\", b.\"Actor\"%",
                "SELECT i.\"FoundationHeader\" AS \"Header\"%", "WITH settled AS MATERIALIZED%"
            ];
            List<string> report = [];
            var reused = true;
            foreach (var pattern in hot)
            {
                var counts = await ScalarAsync<string>($"""
                    SELECT coalesce(sum(calls), 0)::text || ' calls, ' || coalesce(sum(plans), 0)::text || ' plans' FROM pg_stat_statements
                    WHERE dbid = (SELECT oid FROM pg_database WHERE datname = '{shared.Database}') AND query LIKE '{pattern}'
                    """);
                report.Add($"{pattern[^Math.Min(46, pattern.Length)..]}: {counts}");
                var parts = counts.Split(' ');
                var (calls, plans) = (long.Parse(parts[0]), long.Parse(parts[2]));
                // A run sends each of them once, except that the owner now and then needs no load. Far fewer calls
                // means the statement's text has changed and the pattern is stale. A statement that is not reused is
                // planned on every call. One that is reused is planned once on a connection under generic plans and
                // six times otherwise (five trial plans, then the generic one), and the pool may bring a few
                // connections into use while the test measures.
                reused &= calls >= 80 && plans * 2 <= calls;
            }
            Assert.True(reused, string.Join("; ", report));

            // The catalog proof of the pinned source and its table locks are not sent by every pinned transaction: the
            // process proves at each heartbeat and when its proof is older than a second, so the count follows the time
            // the runs took, a few a second. Each run has several pinned transactions, so one proof per transaction
            // would be several hundred calls here, whatever the time.
            var proofs = await ScalarAsync<long>($"""
                SELECT coalesce(sum(calls), 0)::bigint FROM pg_stat_statements
                WHERE dbid = (SELECT oid FROM pg_database WHERE datname = '{shared.Database}')
                    AND query LIKE 'SELECT marker.oid, marker.relnamespace, (%'
                """);
            // The host goes on proving while the statistics are read, so the time runs up to here.
            Assert.InRange(proofs, 1, 10 + 4 * (long)Math.Ceiling(measuring.Elapsed.TotalSeconds));
            // And whatever the time: fewer proofs than pinned transactions, each of which sends the pin statement.
            var pins = await ScalarAsync<long>($"""
                SELECT coalesce(sum(calls), 0)::bigint FROM pg_stat_statements
                WHERE dbid = (SELECT oid FROM pg_database WHERE datname = '{shared.Database}')
                    AND query LIKE 'SELECT pg_catalog.set_config(%pg_catalog.quote_ident(ns.nspname)%'
                """);
            Assert.True(pins >= 300 && proofs * 2 < pins, $"{proofs} proofs for {pins} pinned transactions");

            async Task RunAsync()
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{id.ArtifactId}/execute")
                    { Content = JsonContent.Create(new { }) };
                request.Headers.Add("X-Fixture-Subject", "accepted");
                using var response = await http.SendAsync(request, token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
                var reference = Assert.IsType<string>(receipt.WorkflowExecutionId);
                while (await reads.GetAsync(bound, new(reference), token) is not { Header.Status: Contract.ActorStatus.Finished })
                    await Task.Delay(10, token);
            }
        }
        finally { await shell.StopAsync(CancellationToken.None); }

        async Task<T> ScalarAsync<T>(string sql)
        {
            await using var command = statistics.CreateCommand();
            command.CommandText = sql;
            return (T)(await command.ExecuteScalarAsync(token))!;
        }
    }
}
