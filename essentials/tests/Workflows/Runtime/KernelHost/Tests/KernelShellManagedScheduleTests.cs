using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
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
    private const System.Reflection.BindingFlags Fields = System.Reflection.BindingFlags.Public |
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
    private const string Trigger = "trigger";
    private const string After = "after-trigger";
    private static readonly TimeSpan TimerInterval = TimeSpan.FromSeconds(5);
    private static readonly PersistenceScope Persistence = new(PersistenceScope.DefaultValue);

    [Fact]
    public Task Sqlite_shell_reloads_and_fires_durable_schedules() => RunAsync(postgres: false);

    [Fact]
    public Task Sqlite_managed_replacement_fails_precommit_then_old_schedule_fires() =>
        RunAsync(postgres: false, rejectReplacement: true);

    [SkippableFact]
    public Task PostgreSql_shell_reloads_and_fires_durable_schedules()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KERNEL_SCHEDULE_RUNTIME_POSTGRES")),
            "Requires dedicated Foundation and Runtime PostgreSQL databases.");
        return RunAsync(postgres: true);
    }

    private static async Task RunAsync(bool postgres, bool rejectReplacement = false)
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
            await RunCoreAsync(provider, foundation, runtime, path, token, rejectReplacement);
        }
        finally { directory?.Delete(recursive: true); }
    }

    private static async Task RunCoreAsync(string provider, string? foundation, string runtime, string? path, CancellationToken token, bool rejectReplacement)
    {
        var material = ExecutableOf("managed-timer-v1", "original-timer-source", Sequence("sequence",
            Node(Trigger, Types.Timer, [Literal("Interval", "PT5S", "String")]), Completion(marker: "timer")));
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
        WorkflowActivationResult timerPublication, shadowPublication, cronPublication;
        await using (var publisher = OpenShell())
        {
            await publisher.GetRequiredService<KernelShellStorage>().InstallAsync(token);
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
        }

        var timerScope = new TriggerScope(Persistence, null);
        var timerKey = $"schedule:{timer.Identity.DefinitionId}:{Trigger}";
        RuntimeKernelScheduleControl? originalControl = null;
        RuntimeIngressReservation? originalClaim = null;
        if (rejectReplacement)
        {
            await using var rejecting = OpenShell(new RefuseReplacement("managed-rejected-v2", timerPublication.Slot.Revision + 1));
            var scopes = rejecting.GetRequiredService<IServiceScopeFactory>();
            (originalControl, originalClaim) = await AuthorityAsync(rejecting);
            Assert.Equal(timerPublication.Slot.ActiveActivationId, originalControl.Owner?.ActivationId);
            Assert.Equal(timerPublication.Slot.Revision, originalClaim.OwnerRevision);
            var candidateMaterial = ExecutableOf("managed-rejected-v2", timer.Identity.DefinitionId, Sequence("sequence",
                Node(Trigger, Types.Timer, [Literal("Interval", "PT1S", "String")]), Completion(marker: "rejected")));
            var candidate = PublishedVersion(candidateMaterial, timer.Identity.DefinitionId, "3");
            var gate = rejecting.GetRequiredService<RefuseReplacement>();
            var refused = await PublishAsync(scopes, candidate, null, timerPublication.Slot.Revision, gate);
            Assert.True(gate.Refused, refused.Diagnostic);
            Assert.False(refused.Succeeded);
            Assert.Equal(WorkflowActivationStep.SlotTransition, refused.FailedStep);
            Assert.Contains("fixture rejected the written managed replacement", refused.Diagnostic);
        }

        await using (var host = OpenShell())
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
                if (rejectReplacement)
                {
                    var (control, claim) = await AuthorityAsync(host);
                    Assert.Equal(JsonSerializer.Serialize(originalControl), JsonSerializer.Serialize(control));
                    Assert.Equal(JsonSerializer.Serialize(originalClaim), JsonSerializer.Serialize(claim));
                }
                var timerRun = await VerifyAsync(host, timer, material.Identity, timerPublication, tenant: null);
                if (rejectReplacement)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), token);
                    await using var read = await host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
                    var store = read.ServiceProvider.GetRequiredService<IRuntimeKernelScheduleOccurrenceRetirementStore>();
                    var observed = (await store.ListMaterializedAsync(timerScope, null, 32, token))
                        .Where(x => x.Occurrence.ScheduleKey == timerKey).ToArray();
                    Assert.All(observed, x => Assert.Equal(timerPublication.Slot.ActiveActivationId, x.Occurrence.ActivationId));
                    Assert.Single(observed, x => x.Occurrence.Due == timerRun.Occurrence.Due);
                    Console.WriteLine($"rollback: original control and claim byte-equivalent, slot={timerPublication.Slot.ActiveActivationId}, revision={originalClaim!.OwnerRevision}, original delivery={timerRun.ActorReference}, due={timerRun.Occurrence.Due:O}; one materialized delivery for that due and one continuation");
                    return;
                }
                var shadowRun = await VerifyAsync(host, shadow, material.Identity, shadowPublication, tenant: PersistenceScope.DefaultValue);
                Require(timerRun.Occurrence.ScheduleReference != shadowRun.Occurrence.ScheduleReference && timerRun.ActorReference != shadowRun.ActorReference,
                    "both logical definitions sharing a canonical artifact keep independent timers and workflow births");
                await VerifyAsync(host, cron, cron.Identity, cronPublication, tenant: PersistenceScope.DefaultValue);
            }
            finally { await StopAsync(shell, "initial-cold"); }
        }

        // Let one Timer become due with the Foundation owner down, then replace its Runtime publication before a new owner starts.
        await Task.Delay(TimerInterval + TimeSpan.FromMilliseconds(300), token);
        var replacementMaterial = ExecutableOf("managed-timer-v2", "replacement-timer-source", Sequence("sequence",
            Node(Trigger, Types.Timer, [Literal("Interval", "PT5S", "String")]), Completion(marker: "republished-timer")));
        var replacement = PublishedVersion(replacementMaterial, timer.Identity.DefinitionId, "3");
        WorkflowActivationResult republished;
        await using (var publisher = OpenShell())
        {
            await publisher.GetRequiredService<KernelShellStorage>().InstallAsync(token);
            var scopes = publisher.GetRequiredService<IServiceScopeFactory>();
            await using (var write = await scopes.CreateAsyncScopeAsync(Persistence))
                await write.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(replacementMaterial, token);
            republished = await PublishAsync(scopes, replacement, tenant: PersistenceScope.DefaultValue,
                expectedRevision: timerPublication.Slot.Revision);
        }
        await using (var restarted = OpenShell())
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
            finally { await StopAsync(shell, "replacement-cold"); }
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

        static async Task StopAsync(KernelShellRuntime shell, string phase)
        {
            var owner = Field(shell, "_owner");
            var hosted = Field(owner, "_service");
            var startup = Field(hosted, "_startup") as Task<Kernel.Runtime.Hosting.RuntimeNode>;
            var node = startup?.IsCompletedSuccessfully == true ? startup.Result : null;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var observation = stop.Token.UnsafeRegister(_ => Snapshot("deadline"), null);
            Snapshot("enter");
            try { await new StopKernelShell(shell).TerminateAsync(stop.Token); }
            finally { Snapshot("exit"); }

            void Snapshot(string stage)
            {
                try
                {
                    var halt = Field(node, "_halted") as Task;
                    var runtime = node?.Runtime;
                    var line = $"stop-probe owner={phase}/{node?.Node ?? "unavailable"} stage={stage} elapsed-ms={watch.ElapsedMilliseconds} " +
                        $"maintenance={Status(shell, "_maintenance")} startup={startup?.Status} host-stop={Status(hosted, "_shutdown")} " +
                        $"halt={halt?.Status} pass-loop={Status(node, "_loop")} releases={Status(node, "_releases")} " +
                        $"heartbeat={Status(node, "_heartbeats")} beside={Status(node, "_besideRun")} " +
                        $"runtime-stop={Status(runtime, "_stopping")} runtime-joined={Status(runtime, "_stopJoined")} " +
                        $"runtime-idle={Status(Field(runtime, "_idle"), "m_task")} " +
                        $"kill={Cancelled(node, "_kill")} heartbeat-end={Cancelled(node, "_heartbeatsExit")} beside-end={Cancelled(node, "_besideEnd")}";
                    if (stage == "deadline") line += $" halt-await={AwaitChain(halt, 3)}";
                    Console.Error.WriteLine(line);
                }
                catch (Exception error) { Console.Error.WriteLine($"stop-probe owner={phase} stage={stage} observer-error={error.GetType().Name}"); }
            }

            // Pinned local diagnostic. The runtime can advance the state while it is being sampled.
            static string AwaitChain(Task? task, int depth)
            {
                if (task is null) return "unavailable";
                var machine = Field(task, "StateMachine");
                if (machine is null || depth == 0) return $"{task.GetType().Name}:{task.Status}";
                var state = Field(machine, "<>1__state");
                var awaited = machine.GetType().GetFields(Fields)
                    .Where(field => field.Name.StartsWith("<>u__", StringComparison.Ordinal))
                    .Select(field => Field(field.GetValue(machine), "m_task") as Task)
                    .FirstOrDefault(candidate => candidate is not null);
                return $"{machine.GetType().Name}[{state}]:{task.Status}/{AwaitChain(awaited, depth - 1)}";
            }

            static string Status(object? target, string name) => (Field(target, name) as Task)?.Status.ToString() ?? "unavailable";
            static bool? Cancelled(object? target, string name) => (Field(target, name) as CancellationTokenSource)?.IsCancellationRequested;
            static object? Field(object? target, string name) => target?.GetType().GetField(name, Fields)?.GetValue(target);
        }

        async Task<(RuntimeKernelScheduleControl, RuntimeIngressReservation)> AuthorityAsync(ServiceProvider provider)
        {
            await using var read = await provider.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
            return (Assert.IsType<RuntimeKernelScheduleControl>(await read.ServiceProvider.GetRequiredService<IRuntimeKernelScheduleControlReader>()
                    .FindAsync(timerScope, timerKey, token)),
                Assert.IsType<RuntimeIngressReservation>(await read.ServiceProvider.GetRequiredService<IRuntimeIngressReservationReader>()
                    .FindAsync(timerScope, RuntimeKernelScheduleOccurrence.ReservationType, RuntimeKernelScheduleOccurrence.ReservationKey(timerKey), token)));
        }

        ServiceProvider OpenShell(RefuseReplacement? gate = null)
        {
            var storage = KernelShellStorage.CreateManagedSchedulesQualification(provider, path, foundation);
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddSingleton<TimeProvider>(new SkewedRuntimeClock());
            services.AddLogging(builder => builder.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning));
            KernelRuntimeFixture.Add(services, provider, runtime);
            if (gate is not null)
            {
                services.AddSingleton(gate);
                services.ConfigureDbContext<RuntimeSqliteDbContext>(options => options.AddInterceptors(gate));
            }
            new WorkflowsRuntimeKernelHostingFeature().ConfigureServices(services, storage);
            Compiled.RegisterFixtureActivities(services);
            new WorkflowsRuntimeKernelFeature().PostConfigureServices(services);
            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        }

        async Task<WorkflowActivationResult> PublishAsync(IServiceScopeFactory publishingScopes, WorkflowExecutable executable, string? tenant,
            long expectedRevision = 0, RefuseReplacement? gate = null)
        {
            await using var scope = await publishingScopes.CreateAsyncScopeAsync(Persistence);
            var provider = scope.ServiceProvider;
            await provider.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
            var identity = executable.Identity;
            var now = provider.GetRequiredService<TimeProvider>().GetUtcNow();
            var source = new WorkflowExecutableSourceReference("candidate", identity.ArtifactId, "definition", identity.DefinitionId,
                identity.ArtifactVersion, identity.DefinitionId, identity.DefinitionVersionId, identity.ArtifactVersion, now, now,
                WorkflowExecutableReferenceScope.Published, TenantId: tenant);
            if (gate is not null) gate.Armed = true;
            var result = await provider.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(new(executable, source,
                KernelServing.DefaultSlotName, $"publish-{identity.DefinitionId}-{identity.ArtifactId}", WorkflowActivationSource.Publishing, expectedRevision), token);
            if (gate is null) Require(result.Succeeded, $"publication of {identity.ArtifactId} failed at {result.FailedStep}: {result.Diagnostic}");
            return result;
        }
    }

    private sealed class RefuseReplacement(string artifact, long revision) : DbTransactionInterceptor
    {
        public bool Armed { get; set; }
        public bool Refused { get; private set; }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!Armed || Refused) return result;
            var entities = eventData.Context!.Model.GetEntityTypes().ToArray();
            var control = entities.Single(e => e.ClrType.Name == "RuntimeKernelScheduleControlEntity").GetTableName()!;
            var claim = entities.Single(e => e.ClrType.Name == "RuntimeIngressReservationEntity").GetTableName()!;
            await using var command = transaction.Connection!.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""SELECT count(*) FROM "{control}" WHERE instr("ContentJson", $candidate) > 0""";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "$candidate";
            parameter.Value = artifact;
            command.Parameters.Add(parameter);
            if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) != 1) return result;
            command.Parameters.Clear();
            command.CommandText = $"""SELECT count(*) FROM "{claim}" WHERE coalesce(json_extract("ContentJson", '$.OwnerRevision'), json_extract("ContentJson", '$.ownerRevision')) = $revision""";
            parameter = command.CreateParameter();
            parameter.ParameterName = "$revision";
            parameter.Value = revision;
            command.Parameters.Add(parameter);
            Assert.Equal(1, Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)));
            Refused = true;
            Console.WriteLine($"rollback boundary: same uncommitted EF transaction contains candidate control {artifact} and replacement reservation revision {revision}");
            throw new InvalidOperationException("The fixture rejected the written managed replacement before commit.");
        }
    }

    private static WorkflowExecutable PublishedVersion(WorkflowExecutable material, string definition, string version) =>
        new(material.Identity with { DefinitionId = definition, DefinitionVersionId = $"{definition}-{version}", ArtifactVersion = version },
            material.RootActivity, material.ResumeTargets, material.CreatedAt, material.CompatibilityMetadata, material.IncidentStrategy);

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
