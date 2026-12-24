using System.Text.Json;
using CShells;
using Elsa.Activities;
using Elsa.Activities.Http;
using Elsa.ActorFoundation.Hosting;
using Elsa.Workflows.Runtime.Core.Configuration;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Kernel.Foundation.Hosting;
using Kernel.Native;
using KernelWorkflowActor = Kernel.WorkflowActor.WorkflowActor;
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

public sealed class KernelShellChildExecutableTests
{
    private static readonly PersistenceScope Scope = new(PersistenceScope.DefaultValue);

    [Fact]
    public Task Sqlite_shell_pins_the_canonical_material_of_a_child() => RunAsync(postgres: false);

    [SkippableFact]
    public Task PostgreSql_shell_pins_the_canonical_material_of_a_child()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KERNEL_CHILD_RUNTIME_POSTGRES")),
            "Requires dedicated Foundation and Runtime PostgreSQL databases.");
        return RunAsync(postgres: true);
    }

    private static async Task RunAsync(bool postgres)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var token = deadline.Token;
        var directory = postgres ? null : Directory.CreateTempSubdirectory("kernel-child-executable-");
        try
        {
            var provider = postgres ? "PostgreSql" : "Sqlite";
            var path = directory is null ? null : Path.Combine(directory.FullName, "foundation.db");
            var foundation = postgres ? Connection("KERNEL_PREVIEW_POSTGRES") : null;
            var runtime = postgres ? Connection("KERNEL_CHILD_RUNTIME_POSTGRES")
                : new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory!.FullName, "runtime.db"), Pooling = false }.ToString();
            if (foundation is not null)
                Check(new NpgsqlConnectionStringBuilder(foundation).Database != new NpgsqlConnectionStringBuilder(runtime).Database,
                    "Foundation and Runtime use independent databases");
            await RunAsync(provider, foundation, runtime, path, token);
        }
        finally { directory?.Delete(recursive: true); }
    }

    private static async Task RunAsync(string provider, string? foundation, string runtime, string? path, CancellationToken token)
    {
        var source = ExecutableOf("protected-child-v1", "original-source", Sequence("root",
            Node("wait", Types.Event, [Literal("EventName", "release-protected-child"), Literal("CanStartWorkflow", false, "Boolean")]),
            WriteLine("finished", Literal("text", "child continued from the stored executable"))));
        var material = WithIdentity(source.Identity);
        // A later publication can reuse the canonical behavior under a different logical source.
        var child = WithIdentity(source.Identity with
        {
            DefinitionId = "protected-child", DefinitionVersionId = "protected-child-v2", ArtifactVersion = "2"
        });
        var parent = ExecutableOf("dispatch-parent-v1", "dispatch-parent", Sequence("root",
            Node("http", Types.HttpEndpoint, [Literal("Path", "dispatch-parent"), Literal("SupportedMethods", new[] { "GET", "POST" }),
                Literal("CanStartWorkflow", true, "Boolean")]),
            Node("dispatch", Types.Dispatch, [Literal("WorkflowDefinitionId", child.Identity.DefinitionId),
                Literal("WaitForCompletion", true, "Boolean")])));
        WorkflowExecutable WithIdentity(WorkflowExecutableIdentity identity) => new(identity, source.RootActivity, source.ResumeTargets,
            source.CreatedAt, source.CompatibilityMetadata, new(WorkflowExecutableInputContract.CurrentVersion, []), source.Dependencies,
            source.RuntimeRequirements, source.StorageDriverRequirements, source.IncidentStrategy);
        var scope = EmbeddedTenant.Bind(Scope.Value);
        var definitions = new[] { child, parent };

        await using (var publisher = OpenShell())
        {
            await using var childScope = await publisher.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
            var services = childScope.ServiceProvider;
            await services.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
            await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(material, token);
            foreach (var executable in definitions) await PublishAsync(services, executable);
            var selected = publisher.GetRequiredService<KernelServing>().Slots.Single(slot => slot.DefinitionId == child.Identity.DefinitionId).Workflow;
            Check(selected.Definition == child.Identity.DefinitionId && selected.ExecutableSelection == JsonSerializer.Serialize(material.Identity),
                "the live publication serves the canonical stored material under its own logical definition");
        }

        Contract.ActorRef childRef;
        Contract.ActorRef parentRef;
        await using (var services = OpenShell())
        {
            var shell = services.GetRequiredService<KernelShellRuntime>();
            await new StartKernelShell(shell).InitializeAsync(token);
            try
            {
                var serving = services.GetRequiredService<KernelServing>();
                var parentSlot = serving.Slots.Single(slot => slot.DefinitionId == parent.Identity.DefinitionId);
                var index = services.GetRequiredKeyedService<ITriggerIndex>(TriggerReach.Request);
                var trigger = Assert.Single(KernelActivationCoordinator.DescribeTriggers(parentSlot.Workflow, index.ActivityTypes,
                    slot: parentSlot));
                var start = Assert.IsType<TriggerStart>(trigger.Start);
                Assert.Equal(TriggerReach.Request, start.Reach);
                Assert.NotNull(trigger.ServedStart);
                var plainStart = KernelWorkflowActor.Start(NativeExecutionModel.Start("host-plan"));
                Check(!plainStart.TypeData.Contains("ExecutableSelection", StringComparison.Ordinal) &&
                    KernelExecutableSelection.Read(plainStart.Type, plainStart.TypeData) is { Executable: null, Workflow: "host-plan" },
                    "a historical start without selection retains the same header shape");
                var admitted = await services.GetRequiredService<IWorkflowEvents>().RequestAsync(start.Key,
                    JsonSerializer.SerializeToElement(new { method = "POST", path = "dispatch-parent" }),
                    new RequestOptions("protected-parent", DateTimeOffset.UtcNow.AddSeconds(5), ServedStart: trigger.ServedStart)
                    {
                        StartWithoutReply = true
                    }, token);
                Assert.Equal(EventReplyStatus.Accepted, admitted.Status);
                parentRef = new(Assert.IsType<string>(admitted.RunId));
                var reads = await shell.ReadAsync(token);
                var parentActor = await WaitAsync(() => reads.GetAsync(scope, parentRef, token), actor => actor is not null, token);
                Assert.Equal(parent.Identity, KernelExecutableSelection.Read(parentActor!.Header.Type, parentActor.Header.TypeData)?.Executable);

                await using var runtimeScope = await services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
                var runtimeServices = runtimeScope.ServiceProvider;
                var pins = runtimeServices.GetRequiredService<IRuntimeKernelExecutablePinStore>();
                var pin = await WaitAsync(async () =>
                {
                    var parentState = Assert.IsType<Contract.ActorView>(await reads.GetAsync(scope, parentRef, token));
                    Assert.True(parentState.Header.Status == Contract.ActorStatus.Running && parentState.Park is null,
                        parentState.Header.Fault ?? parentState.Park?.OpenResolution);
                    var through = await pins.ReadOpenTailAsync(Scope, token);
                    return through is null ? null : (await pins.ListOpenAsync(Scope, null, through, 16, token)).Items.Single();
                }, item => item is not null, token);
                childRef = new(pin!.ActorReference);
                var waiting = await WaitAsync(() => reads.GetAsync(scope, childRef, token),
                    item => item?.Header.Status == Contract.ActorStatus.Running, token);
                Check(pin.Executable == material.Identity && pin.Tenant == scope.Tenant &&
                    waiting!.Header.Labels.GetValueOrDefault("definition") == child.Identity.DefinitionId,
                    "the installed child retains the canonical material and the selected logical definition");

                var slot = await runtimeServices.GetRequiredService<IWorkflowActivationAuthority>().FindAsync(child.Identity.DefinitionId,
                    KernelServing.DefaultSlotName, token);
                Check(slot is not null && (await runtimeServices.GetRequiredService<IWorkflowActivationCoordinator>().DeactivateAsync(
                    new(child, KernelServing.DefaultSlotName, WorkflowActivationSource.Publishing, slot.Revision), token)).Succeeded,
                    "the child's definition was unpublished while its committed run waited");
                var sources = runtimeServices.GetRequiredService<IWorkflowExecutableSourceReferenceStore>();
                var sourceId = WorkflowActivationReferenceIdentity.Create(slot!.ActiveActivationId!);
                Check(await sources.RetireAsync(sourceId, TimeProvider.System.GetUtcNow(), "qualification retired the unpublished source", token),
                    "the unpublished activation source no longer roots its artifact");
                var materials = runtimeServices.GetRequiredService<IWorkflowExecutableStore>();
                Check((await materials.ListMaterialRetentionRootIdsAsync(token)).Contains(child.Identity.ArtifactId) &&
                    await materials.FindAsync(child.Identity.ArtifactId, token) is not null,
                    "the live child still retains the unpublished executable through the physical material store");

                await RefuseReplacedIdentityAsync(services, serving, runtimeServices, pins);
            }
            finally { await StopAsync(shell); }
        }

        await using (var services = OpenShell())
        {
            var shell = services.GetRequiredService<KernelShellRuntime>();
            await new StartKernelShell(shell).InitializeAsync(token);
            try
            {
                var registry = services.GetRequiredService<KernelServing>().Registry;
                Check(!registry.Contains(child.Identity.ArtifactId),
                    "the cold installed owner does not serve the unpublished artifact");
                registry.Add(new Workflow(child.Identity.ArtifactId, TestWf.WriteLine("unrelated", "replacement"),
                    definition: child.Identity.DefinitionId) { ExecutableSelection = "unrelated material" });
                var reads = await shell.ReadAsync(token);
                var ingress = await shell.IngressAsync(token);
                var release = await ingress.SendAsync(scope, new Contract.Target.Ref(childRef), "continue-protected-child",
                    NativeKinds.Resume, JsonSerializer.Serialize(new ResumeStimulus("release-protected-child")), cancellationToken: token);
                Check(release.Outcome == Contract.AdmissionOutcome.Accepted, "the exact committed child accepted its resume after restart");
                var terminal = await WaitAsync(() => reads.GetAsync(scope, childRef, token),
                    item => item?.Header.Status == Contract.ActorStatus.Finished, token);
                Check(registry.Get(child.Identity.ArtifactId).ExecutableSelection == JsonSerializer.Serialize(material.Identity),
                    "the cold owner replaced the stale same-ID plan with the exact retained executable before resuming");
                await WaitAsync(() => reads.GetAsync(scope, parentRef, token), item => item?.Header.Status == Contract.ActorStatus.Finished, token);
                // The startup worker applies the shell's configured policy before it starts observing store changes.
                var retention = await WaitAsync(() => shell.ReadRetentionStatusAsync(token), status => status.State != "evaluating", token);
                Assert.Equal("disabled", retention.State);
                Assert.Equal(new Contract.ActorRetentionWindows(), retention.Effective);
                var foundationStore = await services.GetRequiredService<KernelShellStorage>().OpenAsync(token);
                var policy = await foundationStore.RetentionPolicies.ReadRetentionPolicyAsync(scope, token);
                var applied = await foundationStore.RetentionPolicies.TryApplyRetentionPolicyAsync(scope, policy.Revision,
                    new(Finished: TimeSpan.Zero), long.MaxValue, cancellationToken: token);
                Check(applied.Outcome == Contract.ActorRetentionPolicyChangeOutcome.Applied, "the prepared profile configures terminal retirement");
                var retired = await foundationStore.AdmitRetentionDelete(scope, childRef, terminal!.Selection!, token);
                Check(retired.Outcome == Contract.AdmissionOutcome.Accepted, "the selected Delete admitted the exact terminal child");
                await WaitAsync(() => reads.GetAsync(scope, childRef, token), item => item is null, token);

                await using var runtimeScope = await services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
                var stores = runtimeScope.ServiceProvider;
                var pins = stores.GetRequiredService<IRuntimeKernelExecutablePinStore>();
                await WaitAsync(() => pins.ReadOpenTailAsync(Scope, token), cursor => cursor is null, token);
                Check((await pins.ListPinnedExecutableArtifactIdsAsync(token)).Count == 0,
                    "installed housekeeping released the exact retired birth's pin");
                var materials = stores.GetRequiredService<IWorkflowExecutableStore>();
                // The slot still serves the child's activation, so its executable protection row (#6350) keeps the
                // material rooted after the birth's pin is gone; only a superseded and released row lets it go.
                Check((await materials.ListMaterialRetentionRootIdsAsync(token)).Contains(child.Identity.ArtifactId),
                    "the child's activation keeps its material rooted through the protection row once the pin is released");
            }
            finally { await StopAsync(shell); }
        }

        ServiceProvider OpenShell()
        {
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddLogging(builder => builder.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning));
            services.Configure<WorkflowExecutableGarbageCollectionOptions>(options => options.ArtifactCreationGracePeriod = TimeSpan.Zero);
            KernelRuntimeFixture.Add(services, provider, runtime);
            new WorkflowsRuntimeKernelHostingFeature { Provider = provider, SqlitePath = path, PostgresConnectionString = foundation }
                .ConfigureServices(services);
            new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
            new Elsa.Http.HttpFeature(new CShells.Features.ShellFeatureContext(new ShellSettings(new ShellId("default")), []))
                .ConfigureServices(services);
            new KernelActivitiesHttpFeature().ConfigureServices(services);
            Compiled.RegisterFixtureActivities(services, projectPrototypeRequests: false);
            UseRegisteredHttpActivities(services);
            new WorkflowsRuntimeKernelFeature().PostConfigureServices(services);
            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        }

        async Task PublishAsync(IServiceProvider services, WorkflowExecutable executable)
        {
            var identity = executable.Identity;
            await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
            var now = TimeProvider.System.GetUtcNow();
            var source = new WorkflowExecutableSourceReference("candidate", identity.ArtifactId, "definition", identity.DefinitionId,
                identity.ArtifactVersion, identity.DefinitionId, identity.DefinitionVersionId, identity.ArtifactVersion, now, now,
                WorkflowExecutableReferenceScope.Published);
            var published = await services.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(new(executable, source,
                KernelServing.DefaultSlotName, "publish-" + identity.ArtifactId, WorkflowActivationSource.Publishing, 0), token);
            Assert.True(published.Succeeded, $"Publication of {identity.ArtifactId} failed. {published.Diagnostic}");
        }

        async Task RefuseReplacedIdentityAsync(IServiceProvider shellServices, KernelServing serving, IServiceProvider runtimeServices,
            IRuntimeKernelExecutablePinStore pins)
        {
            var old = ExecutableOf("reused-artifact-id", "reused-definition", WriteLine("first-body", Literal("text", "old")));
            var newRoot = WriteLine("replacement-body", Literal("text", "replacement"));
            var replacement = new WorkflowExecutable(old.Identity with { ArtifactHash = "different-full-hash" }, newRoot,
                old.ResumeTargets, old.CreatedAt, old.CompatibilityMetadata, old.IncidentStrategy);
            var material = runtimeServices.GetRequiredService<IWorkflowExecutableStore>();
            await material.SaveAsync(old, token);
            var selectedStart = KernelWorkflowActor.Start(NativeExecutionModel.Start(MapPrototype(old)));
            Check(await material.DeleteAsync(old.Identity.ArtifactId, token), "old unreferenced material was removed before protection");
            await material.SaveAsync(replacement, token);
            var protector = new KernelExecutableProtection(shellServices.GetRequiredService<IServiceScopeFactory>(), Scope, scope, serving,
                shellServices.GetRequiredService<KernelShellStorage>(), TimeProvider.System,
                shellServices.GetRequiredService<ILogger<KernelExecutableProtection>>());
            var decision = await protector.ProtectAsync([new(scope.Tenant, new(new string('A', 64)), selectedStart.Type,
                selectedStart.TypeData, "fixture-issuance")], token);
            Check(decision == ChildBirthProtectionOutcome.Refused &&
                !(await pins.ListPinnedExecutableArtifactIdsAsync(token)).Contains(replacement.Identity.ArtifactId),
                "an exact selection refused replacement material under a reused artifact ID");
        }
    }

    private static async Task<T> WaitAsync<T>(Func<ValueTask<T>> read, Func<T, bool> completed, CancellationToken token)
    {
        while (true)
        {
            var value = await read();
            if (completed(value)) return value;
            await Task.Delay(50, token);
        }
    }

    private static async Task StopAsync(KernelShellRuntime shell)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await new StopKernelShell(shell).TerminateAsync(stop.Token);
    }

    private static string Connection(string name) => Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"Supply a dedicated test database in {name}.");

    private static void Check(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }
}
