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
        var witness = Environment.GetEnvironmentVariable("ELSA_LOCAL_SHUTDOWN_WITNESS");
        var retain = !postgres && witness is not null && File.Exists(Path.Combine(witness, "trace-exact-lease"));
        var directory = postgres ? null : retain ? Directory.CreateDirectory(Path.Combine(witness!, "stores")) :
            Directory.CreateTempSubdirectory("kernel-managed-schedules-");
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
        finally { if (!retain) directory?.Delete(recursive: true); }
    }

    private static async Task RunCoreAsync(string provider, string? foundation, string runtime, string? path, CancellationToken token)
    {
        if (Environment.GetEnvironmentVariable("ELSA_LOCAL_SHUTDOWN_WITNESS") is { } reopen && File.Exists(Path.Combine(reopen, "takeover")))
        {
            await VerifyTakeoverAsync(reopen);
            return;
        }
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
            }
            finally { await StopAsync(shell, initialStop); }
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
            finally
            {
                if (Environment.GetEnvironmentVariable("ELSA_LOCAL_SHUTDOWN_WITNESS") is { } witness && File.Exists(Path.Combine(witness, "inject")))
                {
                    File.WriteAllText(Path.Combine(witness, "arm-store-entry"), "");
                    using var entryDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    while (!File.Exists(Path.Combine(witness, "store-entry"))) await Task.Delay(20, entryDeadline.Token);
                }
                if (Environment.GetEnvironmentVariable("ELSA_LOCAL_SHUTDOWN_WITNESS") is { } output && File.Exists(Path.Combine(output, "hold-runtime")))
                {
                    await using var writer = new SqliteConnection(runtime);
                    await writer.OpenAsync(token);
                    await using var writeLock = writer.BeginTransaction(deferred: false);
                    File.WriteAllText(Path.Combine(output, "arm-runtime-writer"), "");
                    using var entryDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    var entered = File.Exists(Path.Combine(output, "trace-exact-lease")) ? "selection.private.json" : "runtime-job-entered";
                    while (!File.Exists(Path.Combine(output, entered))) await Task.Delay(20, entryDeadline.Token);
                    var release = Task.Run(async () =>
                    {
                        await Task.Delay(TimeSpan.FromSeconds(8));
                        await writeLock.RollbackAsync();
                    });
                    await RecordLateStateAsync("writer-held", output);
                    try { await StopAsync(shell, replacementStop); }
                    finally
                    {
                        await RecordLateStateAsync("stop-returned", output);
                        await release;
                        await Task.Delay(TimeSpan.FromSeconds(3));
                        await RecordLateStateAsync("after-writer-release", output);
                    }
                }
                else await StopAsync(shell, replacementStop);
            }
        }

        async Task VerifyTakeoverAsync(string witness)
        {
            using var selection = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(witness, "selection.private.json"), token));
            var expected = selection.RootElement.GetProperty("Occurrence").GetString();
            var job = selection.RootElement.GetProperty("job");
            var originalDeadline = job.GetProperty("OfferDeadline").GetInt64();
            var stopLog = new SqliteScheduleStopLog("fresh-process-takeover");
            await using var host = OpenShell(stopLog);
            var shell = host.GetRequiredService<KernelShellRuntime>();
            await new StartKernelShell(shell).InitializeAsync(token);
            try
            {
                var scopes = host.GetRequiredService<IServiceScopeFactory>();
                var runs = host.GetRequiredService<KernelRuns>();
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                wait.CancelAfter(TimeSpan.FromSeconds(18));
                RuntimeKernelScheduleMaterializedOccurrence? result = null;
                var continuationCount = 0;
                while (!wait.IsCancellationRequested)
                {
                    var found = await FindExactAsync(wait.Token);
                    if (found is not null)
                    {
                        var actor = await runs.GetAsync(new(found.ActorReference), wait.Token);
                        if (actor.Run is { View.Header.Status: Contract.ActorStatus.Finished })
                        {
                            var history = await runs.ReadSequencedJournalAsync(new(found.ActorReference), 0, null, 64, wait.Token);
                            continuationCount = history?.Items.Count(IsCompletion) ?? 0;
                            if (continuationCount > 0) { result = found; break; }
                        }
                    }
                    await Task.Delay(100, wait.Token);
                }
                Require(result is not null && continuationCount == 1, "the exact recovered occurrence finished its authored continuation once");
                var occurrence = result!.Occurrence;
                Require(occurrence.ScheduleReference == job.GetProperty("Reference").GetString() &&
                    occurrence.TimerDeliveryId == job.GetProperty("Timer").GetString() &&
                    occurrence.ArmGeneration == job.GetProperty("Arm").GetInt64() &&
                    occurrence.Due.ToUnixTimeMilliseconds() == job.GetProperty("Due").GetInt64() &&
                    occurrence.AcceptBefore.ToUnixTimeMilliseconds() == originalDeadline,
                    "takeover retained the original schedule root, timer, arm, due and original offer deadline");
                var confirmation = await FindExactAsync(token);
                Require(confirmation?.ActorReference == result.ActorReference, "reading the exact receipt again observes the same resulting actor");
                await File.WriteAllTextAsync(Path.Combine(witness, "takeover.private.json"), JsonSerializer.Serialize(new
                {
                    Process = Environment.ProcessId, occurrence.Id, result.ActorReference,
                    Due = occurrence.Due.ToUnixTimeMilliseconds(), OriginalDeadline = originalDeadline, continuationCount
                }), token);

                async Task<RuntimeKernelScheduleMaterializedOccurrence?> FindExactAsync(CancellationToken readToken)
                {
                    await using var read = await scopes.CreateAsyncScopeAsync(Persistence);
                    var ledger = read.ServiceProvider.GetRequiredService<IRuntimeKernelScheduleOccurrenceRetirementStore>();
                    List<RuntimeKernelScheduleMaterializedOccurrence> matching = [];
                    foreach (var tenant in new string?[] { null, PersistenceScope.DefaultValue })
                        matching.AddRange((await ledger.ListMaterializedAsync(new(Persistence, tenant), null, 100, readToken))
                            .Where(entry => entry.Occurrence.Id == expected));
                    return matching.SingleOrDefault();
                }
            }
            finally { await StopAsync(shell, stopLog); }
        }

        async Task RecordLateStateAsync(string phase, string output)
        {
            await using var foundationRead = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            await using var runtimeRead = new SqliteConnection(new SqliteConnectionStringBuilder(runtime)
                { Mode = SqliteOpenMode.ReadOnly }.ToString());
            await foundationRead.OpenAsync();
            await runtimeRead.OpenAsync();
            var owned = await ReadAsync(foundationRead, """SELECT COUNT(*) FROM "Partitions" WHERE "Owner" IS NOT NULL""");
            var epochs = await ReadAsync(foundationRead, """SELECT COALESCE(SUM("Epoch"), 0) FROM Partitions""");
            var lease = await ReadAsync(foundationRead, """SELECT COALESCE(MAX("LeaseUntil"), 0) FROM Nodes""");
            var tickets = await ReadAsync(foundationRead, """SELECT COUNT(*) FROM "Messages" WHERE NOT "Done" AND "Kind" = 'kernel.job'""");
            var completed = await ReadAsync(foundationRead, """SELECT COUNT(*) FROM "Messages" WHERE "Kind" IN ('job-finished', 'kernel.job-finished')""");
            var occurrences = await ReadAsync(runtimeRead, """SELECT COUNT(*) FROM elsa_runtime_kernel_schedule_occurrence""");
            var executableLeases = await ReadAsync(runtimeRead, """SELECT COUNT(*) FROM elsa_runtime_workflow_executable_root_write_lease""");
            await File.AppendAllTextAsync(Path.Combine(output, "late-state.txt"), $"{phase} owned={owned} epochs={epochs} " +
                $"lease-until={lease} lease-left-ms={(lease - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())} tickets={tickets} " +
                $"job-results={completed} occurrence-receipts={occurrences} executable-leases={executableLeases}\n");

            static async Task<long> ReadAsync(SqliteConnection connection, string sql)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                return (long)(await command.ExecuteScalarAsync())!;
            }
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

        static async Task StopAsync(KernelShellRuntime shell, SqliteScheduleStopLog? log)
        {
            log?.BeginStop();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var observation = log?.ObserveDeadline(stop.Token);
            var stopping = new StopKernelShell(shell).TerminateAsync(stop.Token);
            log?.ObserveTask(stopping);
            await stopping;
            log?.EndStop();
            if (Environment.GetEnvironmentVariable("ELSA_LOCAL_SHUTDOWN_WITNESS") is not null)
                Console.Error.WriteLine($"runtime-stop-control {Kernel.Foundation.Contracts.LocalStopObservation.Read()} pool-completed={ThreadPool.CompletedWorkItemCount}");
        }

        ServiceProvider OpenShell(SqliteScheduleStopLog? stopLog = null)
        {
            var storage = KernelShellStorage.CreateManagedSchedulesQualification(provider, path, foundation);
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddSingleton<TimeProvider>(new SkewedRuntimeClock());
            services.AddLogging(builder =>
            {
                builder.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning);
                if (stopLog is not null) builder.AddProvider(stopLog);
            });
            KernelRuntimeFixture.Add(services, provider, runtime);
            new WorkflowsRuntimeKernelHostingFeature().ConfigureServices(services, storage);
            Compiled.RegisterFixtureActivities(services);
            new WorkflowsRuntimeKernelFeature().PostConfigureServices(services);
            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        }

        async Task<WorkflowActivationResult> PublishAsync(IServiceScopeFactory publishingScopes, WorkflowExecutable executable, string? tenant,
            long expectedRevision = 0)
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
            Require(result.Succeeded, $"publication of {identity.ArtifactId} failed at {result.FailedStep}: {result.Diagnostic}");
            return result;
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
