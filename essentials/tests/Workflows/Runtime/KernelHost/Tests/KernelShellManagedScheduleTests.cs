using System.Data.Common;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Real shell composition from durable publication through schedule delivery and committed workflow history.</summary>
public sealed class KernelShellManagedScheduleTests
{
    private const string Trigger = "trigger";
    private const string After = "after-trigger";
    private static readonly TimeSpan TimerInterval = TimeSpan.FromSeconds(5);
    private static readonly PersistenceScope Persistence = new(PersistenceScope.DefaultValue);

    [Fact]
    public Task Sqlite_shell_reloads_and_fires_durable_schedules() => RunAsync(postgres: false);

    [SkippableFact]
    public Task PostgreSql_shell_reloads_and_fires_durable_schedules()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KERNEL_SCHEDULE_RUNTIME_POSTGRES")),
            "Requires dedicated Foundation and Runtime PostgreSQL databases.");
        return RunAsync(postgres: true);
    }

    private static async Task RunAsync(bool postgres)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var token = deadline.Token;
        var directory = postgres ? null : Directory.CreateTempSubdirectory("kernel-managed-schedules-");
        try
        {
            var provider = postgres ? "PostgreSql" : "Sqlite";
            var foundation = postgres ? Connection("KERNEL_PREVIEW_POSTGRES") : null;
            var runtime = postgres ? Connection("KERNEL_SCHEDULE_RUNTIME_POSTGRES") : new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory!.FullName, "runtime.db"),
                Pooling = false
            }.ToString();
            if (foundation is not null)
                Require(new NpgsqlConnectionStringBuilder(foundation).Database != new NpgsqlConnectionStringBuilder(runtime).Database,
                    "PostgreSQL qualification requires separate dedicated Foundation and Runtime databases");
            var path = directory is null ? null : Path.Combine(directory.FullName, "foundation.db");
            await RunCoreAsync(provider, foundation, runtime, path, token);
        }
        finally { directory?.Delete(recursive: true); }
    }

    private static async Task RunCoreAsync(string provider, string? foundation, string runtime, string? path, CancellationToken token)
    {
        var material = ExecutableOf("managed-timer-v1", "original-timer-source", Sequence("sequence",
            Node(Trigger, Types.Timer, [Literal("Interval", "PT5S", "String")]), Completion(marker: "timer")));
        material = WithMode(material, PersistenceMode.Durable);
        var timer = PublishedVersion(material, "managed-timer", "2");
        var shadow = PublishedVersion(material, "managed-shadow-timer", "5");
        var cron = ExecutableOf("managed-cron-v1", "managed-cron", Node("flowchart", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new
            {
                startNodeId = Trigger,
                connections = new[] { new { source = new { nodeId = Trigger, port = "Done" }, target = new { nodeId = After } } }
            }),
            slots: [Slot("Flowchart.Activities",
                Node(Trigger, "Elsa.Cron", [Literal("Expression", "*/2 * * * * *", "String")]), Completion(marker: "cron"))]));
        const string refusedArtifact = "managed-timer-refused";
        var rollback = new RefuseScheduleCommit(refusedArtifact);
        WorkflowActivationResult timerPublication, shadowPublication, cronPublication;
        await using (var publisher = OpenShell(rollback: rollback))
        {
            await publisher.GetRequiredService<KernelShellStorage>().InstallAsync((_, _) => ValueTask.FromResult(false), token);
            var publishingScopes = publisher.GetRequiredService<IServiceScopeFactory>();
            await using (var scope = await publishingScopes.CreateAsyncScopeAsync(Persistence))
            {
                var database = scope.ServiceProvider.GetRequiredService<RuntimeDbContext>();
                await database.Database.MigrateAsync(token);
                await scope.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(material, token);
            }
            timerPublication = await PublishAsync(publishingScopes, timer, tenant: null);
            shadowPublication = await PublishAsync(publishingScopes, shadow, tenant: PersistenceScope.DefaultValue);
            cronPublication = await PublishAsync(publishingScopes, cron, tenant: PersistenceScope.DefaultValue);
            var rejected = ExecutableOf(refusedArtifact, timer.Identity.DefinitionId, Sequence("sequence",
                Node(Trigger, Types.Timer, [Literal("Interval", "PT1S", "String")]), Completion(marker: "refused")));
            var selected = new TriggerScope(Persistence, null);
            var oldControl = await ControlAndClaimsAsync(publishingScopes, selected, timerPublication);
            Assert.Single(oldControl.Claims);

            rollback.Arm();
            var outcome = await PublishAsync(publishingScopes, rejected, tenant: null,
                expectedRevision: timerPublication.Slot.Revision, expectSuccess: false);
            Assert.True(rollback.Observed);
            Assert.Equal(WorkflowActivationStep.SlotTransition, outcome.FailedStep);
            Assert.Null(outcome.CompensationDiagnostic);
            Assert.Equal(timerPublication.Slot.Revision, outcome.Slot.Revision);
            Assert.Equal(timerPublication.Slot.ActiveActivationId, outcome.Slot.ActiveActivationId);
            var remaining = await ControlAndClaimsAsync(publishingScopes, selected, timerPublication);
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(oldControl.Control), JsonSerializer.SerializeToUtf8Bytes(remaining.Control));
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(oldControl.Claims), JsonSerializer.SerializeToUtf8Bytes(remaining.Claims));
        }

        var initialStop = provider == "Sqlite" ? new SqliteScheduleStopLog("initial-cold") : null;
        await using (var host = OpenShell(initialStop))
        {
            var serving = host.GetRequiredService<KernelServing>();
            Require(serving.Capabilities.Schedules && serving.Slots.Count == 0,
                "the cold qualification shell exposes managed schedules and has no in-memory publications");
            var shell = host.GetRequiredService<KernelShellRuntime>();
            await new StartKernelShell(shell).InitializeAsync(token);
            try
            {
                Require(serving.Slots.Select(slot => slot.ActivationId).ToHashSet(StringComparer.Ordinal)
                        .SetEquals([timerPublication.Slot.ActiveActivationId!, shadowPublication.Slot.ActiveActivationId!, cronPublication.Slot.ActiveActivationId!]),
                    "the cold shell restored both logical Timer publications and the Flowchart Cron");
                var timerRun = await VerifyAsync(host, timer, material.Identity, timerPublication, tenant: null);
                var shadowRun = await VerifyAsync(host, shadow, material.Identity, shadowPublication, tenant: PersistenceScope.DefaultValue);
                Require(timerRun.Occurrence.ScheduleReference != shadowRun.Occurrence.ScheduleReference && timerRun.ActorReference != shadowRun.ActorReference,
                    "both logical definitions sharing a canonical artifact keep independent timers and workflow births");
                await VerifyAsync(host, cron, cron.Identity, cronPublication, tenant: PersistenceScope.DefaultValue);
                await using var read = await host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
                var occurrences = read.ServiceProvider.GetRequiredService<IRuntimeKernelScheduleOccurrenceRetirementStore>();
                var delivered = await occurrences.ListMaterializedAsync(new(Persistence, null), null, 32, token);
                Assert.DoesNotContain(delivered, occurrence => occurrence.Occurrence.Executable.ArtifactId == refusedArtifact);
            }
            finally { await StopAsync(shell, initialStop); }
        }

        // Let one Timer become due with the Foundation owner down, then replace its Runtime publication before a new owner starts.
        await Task.Delay(TimerInterval + TimeSpan.FromMilliseconds(300), token);
        var replacementMaterial = ExecutableOf("managed-timer-v2", "replacement-timer-source", Sequence("sequence",
            Node(Trigger, Types.Timer, [Literal("Interval", "PT5S", "String")]), Completion(marker: "republished-timer")));
        replacementMaterial = WithMode(replacementMaterial, PersistenceMode.Durable);
        var replacement = PublishedVersion(replacementMaterial, timer.Identity.DefinitionId, "3");
        WorkflowActivationResult republished;
        await using (var publisher = OpenShell())
        {
            await publisher.GetRequiredService<KernelShellStorage>().InstallAsync((_, _) => ValueTask.FromResult(false), token);
            var scopes = publisher.GetRequiredService<IServiceScopeFactory>();
            await using (var write = await scopes.CreateAsyncScopeAsync(Persistence))
                await write.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(replacementMaterial, token);
            republished = await PublishAsync(scopes, replacement, tenant: PersistenceScope.DefaultValue,
                expectedRevision: timerPublication.Slot.Revision);
        }
        var replacementStop = provider == "Sqlite" ? new SqliteScheduleStopLog("replacement-cold") : null;
        await using (var restarted = OpenShell(replacementStop))
        {
            var shell = restarted.GetRequiredService<KernelShellRuntime>();
            await new StartKernelShell(shell).InitializeAsync(token);
            try
            {
                var carried = await VerifyAsync(restarted, replacement, replacementMaterial.Identity, republished, tenant: PersistenceScope.DefaultValue);
                await using var read = await restarted.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
                var controls = read.ServiceProvider.GetRequiredService<IRuntimeKernelScheduleControlReader>();
                var active = await controls.FindAsync(carried.Occurrence.Scope, carried.Occurrence.ScheduleKey, token);
                Require(active?.Owner?.Continuity is { } continuity && carried.Occurrence.Origin is { TenantId: null } &&
                    carried.Occurrence.Due > republished.Slot.UpdatedAt && carried.Occurrence.Due <= continuity.FoundationActivatedAt,
                    "the installed shell carried the old due Timer by the Foundation clock despite the Runtime process clock skew");
                Console.WriteLine($"ok {provider} republish carried old timer due {carried.Occurrence.Due:O} at Foundation cutover {active!.Owner!.Continuity!.FoundationActivatedAt:O}");
            }
            finally { await StopAsync(shell, replacementStop); }
        }

        async Task<RuntimeKernelScheduleMaterializedOccurrence> VerifyAsync(ServiceProvider host, WorkflowExecutable executable,
            WorkflowExecutableIdentity canonicalMaterial, WorkflowActivationResult publication, string? tenant)
        {
            var scopes = host.GetRequiredService<IServiceScopeFactory>();
            var shellRuns = host.GetRequiredService<KernelRuns>();
            var scope = new TriggerScope(Persistence, tenant);
            var key = $"schedule:{executable.Identity.DefinitionId}:{Trigger}";
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(TimeSpan.FromSeconds(18));
            try
            {
                while (true)
                {
                    await using var read = await scopes.CreateAsyncScopeAsync(Persistence);
                    var ledger = read.ServiceProvider.GetRequiredService<IRuntimeKernelScheduleOccurrenceRetirementStore>();
                    var deliveries = await ledger.ListMaterializedAsync(scope, null, 32, wait.Token);
                    foreach (var delivery in deliveries.Where(item => item.Occurrence.ScheduleKey == key))
                    {
                        var occurrence = delivery.Occurrence;
                        Require(occurrence.Scope == scope && occurrence.ActivationId == publication.Slot.ActiveActivationId &&
                            occurrence.PublicationRevision == publication.Slot.Revision && occurrence.Executable == executable.Identity &&
                            occurrence.TriggerNode == Trigger, $"the occurrence retains exact publication and trigger authority for {key}");
                        var start = JsonSerializer.Deserialize<Contract.StartSpec>(occurrence.PinnedStart);
                        Require(start is not null && KernelExecutableSelection.Read(start.Type, start.TypeData) is { } selection &&
                            selection.Definition == executable.Identity.DefinitionId && selection.Executable == canonicalMaterial,
                            $"the accepted start pins exact canonical material separately from {key}'s logical definition");
                        var mode = executable.PersistenceMode == PersistenceMode.Durable ? Kernel.Native.Modes.Durable : Kernel.Native.Modes.Balanced;
                        Require(JsonSerializer.Deserialize<Kernel.Native.NativeStart>(start!.Input!)?.Mode == mode,
                            $"the managed occurrence pins the publication's {mode} mode");
                        var actor = await shellRuns.GetAsync(new(delivery.ActorReference), wait.Token);
                        if (actor.Run is not { } run || run.View.Header.Status == Contract.ActorStatus.Running) continue;
                        Require(run.View.Header.Status == Contract.ActorStatus.Finished && run.Run.Workflow == executable.Identity.ArtifactId &&
                            run.Run.Definition == executable.Identity.DefinitionId,
                            $"the exact acknowledged birth finished on {executable.Identity.ArtifactId}");
                        var history = await shellRuns.ReadSequencedJournalAsync(new(delivery.ActorReference), 0, null, 64, wait.Token);
                        Require(history is not null && history.Items.Count(IsCompletion) == 1,
                            $"the authored continuation ran once for {executable.Identity.DefinitionId}");
                        Console.WriteLine($"ok {provider} {executable.Identity.DefinitionId} published activation {occurrence.ActivationId} " +
                            $"fired through the managed shell as {delivery.ActorReference}");
                        return delivery;
                    }
                    await Task.Delay(100, wait.Token);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException($"No finished shell run was acknowledged for {key} in occurrence scope {tenant ?? "(unqualified)"}.");
            }
        }

        static async Task StopAsync(KernelShellRuntime shell, SqliteScheduleStopLog? log)
        {
            log?.BeginStop();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var observation = log?.ObserveDeadline(stop.Token);
            var stopping = new StopKernelShell(shell).TerminateAsync(stop.Token);
            log?.ObserveTask(stopping);
            await stopping;
            log?.EndStop();
        }

        async Task<(RuntimeKernelScheduleControl Control, WorkflowTriggerBinding[] Claims)> ControlAndClaimsAsync(
            IServiceScopeFactory scopes, TriggerScope selected, WorkflowActivationResult publication)
        {
            await using var read = await scopes.CreateAsyncScopeAsync(Persistence);
            var services = read.ServiceProvider;
            var controls = services.GetRequiredService<IRuntimeKernelScheduleControlReader>();
            var control = Assert.IsType<RuntimeKernelScheduleControl>(
                await controls.FindAsync(selected, $"schedule:{publication.Slot.WorkflowDefinitionId}:{Trigger}", token));
            var bindings = await services.GetRequiredService<IWorkflowTriggerBindingStore>()
                .ListAllByActivationAsync(publication.Slot.ActiveActivationId!, token);
            return (control, bindings.Where(binding => binding is { IsActive: true, Cardinality: TriggerCardinality.ReservationOnly }).ToArray());
        }

        ServiceProvider OpenShell(SqliteScheduleStopLog? stopLog = null, RefuseScheduleCommit? rollback = null)
        {
            var storage = KernelShellStorage.CreateBuiltIn(provider, path, foundation);
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddSingleton<TimeProvider>(new SkewedRuntimeClock());
            services.AddLogging(builder =>
            {
                builder.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning);
                if (stopLog is not null) builder.AddProvider(stopLog);
            });
            KernelRuntimeFixture.Add(services, provider, runtime);
            if (rollback is not null)
            {
                if (provider == "Sqlite") services.ConfigureDbContext<RuntimeSqliteDbContext>(options => options.AddInterceptors(rollback));
                else services.ConfigureDbContext<RuntimePostgreSqlDbContext>(options => options.AddInterceptors(rollback));
            }
            new Elsa.Workflows.Runtime.Scheduling.WorkflowsRuntimeScheduleCalculationFeature().ConfigureServices(services);
            new Elsa.Activities.Scheduling.KernelActivitiesSchedulingFeature().ConfigureServices(services);
            new WorkflowsRuntimeKernelHostingFeature().ConfigureServices(services, storage);
            var kernel = new WorkflowsRuntimeKernelFeature();
            kernel.ConfigureServices(services);
            Compiled.RegisterFixtureActivities(services);
            kernel.PostConfigureServices(services);
            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        }

        async Task<WorkflowActivationResult> PublishAsync(IServiceScopeFactory publishingScopes, WorkflowExecutable executable, string? tenant,
            long expectedRevision = 0, bool expectSuccess = true)
        {
            await using var scope = await publishingScopes.CreateAsyncScopeAsync(Persistence);
            var provider = scope.ServiceProvider;
            await provider.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
            var identity = executable.Identity;
            var now = provider.GetRequiredService<TimeProvider>().GetUtcNow();
            var source = new WorkflowExecutableSourceReference("candidate", identity.ArtifactId, "definition", identity.DefinitionId,
                identity.ArtifactVersion, identity.DefinitionId, identity.DefinitionVersionId, identity.ArtifactVersion, now, now,
                WorkflowExecutableReferenceScope.Published, TenantId: tenant);
            var result = await provider.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(new(executable, source,
                KernelServing.DefaultSlotName, $"publish-{identity.DefinitionId}-{identity.ArtifactId}", WorkflowActivationSource.Publishing, expectedRevision), token);
            Require(result.Succeeded == expectSuccess,
                $"publication of {identity.ArtifactId} reported {result.Succeeded} at {result.FailedStep}: {result.Diagnostic}");
            return result;
        }
    }

    private static WorkflowExecutable PublishedVersion(WorkflowExecutable material, string definition, string version) =>
        WithMode(material, material.PersistenceMode,
            material.Identity with { DefinitionId = definition, DefinitionVersionId = $"{definition}-{version}", ArtifactVersion = version });

    private static WorkflowExecutable WithMode(WorkflowExecutable material, PersistenceMode? mode, WorkflowExecutableIdentity? identity = null) =>
        new(identity ?? material.Identity, material.RootActivity, material.ResumeTargets, material.CreatedAt, material.CompatibilityMetadata,
            material.InputContract, material.Dependencies, material.RuntimeRequirements, material.StorageDriverRequirements,
            material.IncidentStrategy, mode, material.WorkflowVariables, material.ValuePolicies);

    private sealed class RefuseScheduleCommit(string artifact) : DbTransactionInterceptor
    {
        private bool _armed;
        public bool Observed { get; private set; }

        public void Arm() => _armed = true;

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!_armed || Observed) return result;
            await using var command = transaction.Connection!.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT EXISTS (SELECT 1 FROM "elsa_runtime_kernel_schedule_control" WHERE CAST("ContentJson" AS TEXT) LIKE @artifact)
                   AND EXISTS (SELECT 1 FROM "elsa_runtime_workflow_trigger_binding" WHERE "IsActive" AND "ArtifactId" = @encoded)
                """;
            var parameter = command.CreateParameter();
            parameter.ParameterName = "artifact";
            var encoded = EfRelationalIdentity.Encode(artifact);
            parameter.Value = "%\"" + encoded + "\"%";
            command.Parameters.Add(parameter);
            var claim = command.CreateParameter();
            claim.ParameterName = "encoded";
            claim.Value = encoded;
            command.Parameters.Add(claim);
            if (!Convert.ToBoolean(await command.ExecuteScalarAsync(cancellationToken))) return result;
            Observed = true;
            throw new InvalidOperationException("The schedule control and active claim were staged together. Refuse this commit.");
        }
    }

    private sealed class SkewedRuntimeClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => TimeProvider.System.GetUtcNow().AddMinutes(-2);
    }

    private static ExecutableNode Completion(string marker) => WriteLine(After, Literal("text", marker, "String"));

    private static bool IsCompletion(Contract.SequencedJournalEntry item)
    {
        if (item.Entry is null) return false;
        using var document = JsonDocument.Parse(item.Entry);
        var entry = document.RootElement;
        return entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("NativeStructure", out var version) && version.GetInt32() == 1 &&
            entry.GetProperty("Kind").GetInt32() == 3 && entry.GetProperty("Node").GetString() == After;
    }

    private static string Connection(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value
        ? value : throw new InvalidOperationException($"Set {variable} to a dedicated empty PostgreSQL database.");

    private static void Require(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }
}
