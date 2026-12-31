using Elsa.Actors.Hosting;
using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.Http;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Model;
using EngineWorkflowActor = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class EngineShellChildExecutableTests
{
    private static readonly PersistenceScope Scope = new(PersistenceScope.DefaultValue);

    [Fact]
    public Task Sqlite_shell_pins_the_canonical_material_of_a_child() => RunAsync(server: false);

    [Trait("Database", "Server")]
    [SkippableFact]
    public Task PostgreSql_shell_pins_the_canonical_material_of_a_child()
    {
        ServerTestDatabase.RequireServer();
        return RunAsync(server: true);
    }

    private static async Task RunAsync(bool server)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var token = deadline.Token;
        await using var stores = await EngineTestStores.CreateAsync(server, token);
        await RunAsync(stores.Provider, stores.Foundation, stores.Runtime, stores.FoundationPath, token);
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
        WorkflowExecutable WithIdentity(WorkflowExecutableIdentity identity) => new(identity, source.RootActivity,
            source.CreatedAt, source.CompatibilityMetadata, source.IncidentStrategy, new(WorkflowExecutableInputContract.CurrentVersion, []),
            source.Dependencies, source.RuntimeRequirements, source.StorageDriverRequirements);
        var scope = EmbeddedActorTenant.Bind(Scope.Value);
        var definitions = new[] { child, parent };

        await using (var publisher = OpenShell())
        {
            await using var childScope = await publisher.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
            var services = childScope.ServiceProvider;
            await services.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
            await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(material, token);
            foreach (var executable in definitions) await PublishAsync(services, executable);
            var selected = publisher.GetRequiredService<EngineServing>().Slots.Single(slot => slot.DefinitionId == child.Identity.DefinitionId).Workflow;
            Check(selected.Definition == child.Identity.DefinitionId && selected.ExecutableSelection == JsonSerializer.Serialize(material.Identity),
                "the live publication serves the canonical stored material under its own logical definition");
        }

        ActorCore.ActorRef childRef;
        ActorCore.ActorRef parentRef;
        await using (var services = OpenShell())
        {
            var shell = services.GetRequiredService<EngineShellRuntime>();
            await new StartEngineShell(shell).InitializeAsync(token);
            try
            {
                var serving = services.GetRequiredService<EngineServing>();
                var parentSlot = serving.Slots.Single(slot => slot.DefinitionId == parent.Identity.DefinitionId);
                var index = services.GetRequiredKeyedService<ITriggerIndex>(TriggerReach.Request);
                var trigger = Assert.Single(EngineActivationCoordinator.DescribeTriggers(parentSlot.Workflow, index.ActivityTypes,
                    slot: parentSlot));
                var start = Assert.IsType<TriggerStart>(trigger.Start);
                Assert.Equal(TriggerReach.Request, start.Reach);
                Assert.NotNull(trigger.ServedStart);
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
                Assert.Equal(parent.Identity, EngineExecutableSelection.Read(parentActor!.Header.Type, parentActor.Header.TypeData)?.Executable);

                await using var runtimeScope = await services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
                var runtimeServices = runtimeScope.ServiceProvider;
                var pins = runtimeServices.GetRequiredService<IRuntimeExecutablePinStore>();
                var pin = await WaitAsync(async () =>
                {
                    var parentState = Assert.IsType<ActorCore.ActorView>(await reads.GetAsync(scope, parentRef, token));
                    Assert.True(parentState.Header.Status == ActorCore.ActorStatus.Running && parentState.Park is null,
                        parentState.Header.Fault ?? parentState.Park?.OpenResolution);
                    var through = await pins.ReadOpenTailAsync(Scope, token);
                    return through is null ? null : (await pins.ListOpenAsync(Scope, null, through, 16, token)).Items.Single();
                }, item => item is not null, token);
                childRef = new(pin!.ActorReference);
                var waiting = await WaitAsync(() => reads.GetAsync(scope, childRef, token),
                    item => item?.Header.Status == ActorCore.ActorStatus.Running, token);
                Check(pin.Executable == material.Identity && pin.Tenant == scope.Tenant &&
                    waiting!.Header.Labels.GetValueOrDefault("definition") == child.Identity.DefinitionId,
                    "the installed child retains the canonical material and the selected logical definition");
                Assert.Equal(new Dictionary<string, int> { [parent.Identity.ArtifactId] = 1, [child.Identity.ArtifactId] = 1 },
                    await services.GetRequiredService<EngineRuns>().CountByExecutableAsync(token));

                var slot = await runtimeServices.GetRequiredService<IWorkflowActivationAuthority>().FindAsync(child.Identity.DefinitionId,
                    EngineServing.DefaultSlotName, token);
                Check(slot is not null && (await runtimeServices.GetRequiredService<IWorkflowActivationCoordinator>().DeactivateAsync(
                    new(child, EngineServing.DefaultSlotName, WorkflowActivationSource.Publishing, slot.Revision), token)).Succeeded,
                    "the child's definition was unpublished while its committed run waited");
                var sources = runtimeServices.GetRequiredService<IWorkflowExecutableSourceReferenceStore>();
                var sourceId = WorkflowActivationReferenceIdentity.Create(slot!.ActiveActivationId!);
                Check(await sources.RetireAsync(sourceId, TimeProvider.System.GetUtcNow(), "qualification retired the unpublished source", token),
                    "the unpublished activation source no longer roots its artifact");
                var materials = runtimeServices.GetRequiredService<IWorkflowExecutableStore>();
                Check(await runtimeServices.GetRequiredService<RuntimeDbContext>().IsHeldAsync(child.Identity.ArtifactId, token) &&
                    await materials.FindAsync(child.Identity.ArtifactId, token) is not null,
                    "the live child still retains the unpublished executable through its pin");

                await RefuseReplacedIdentityAsync(services, serving, runtimeServices);
            }
            finally { await StopAsync(shell); }
        }

        await using (var services = OpenShell())
        {
            var shell = services.GetRequiredService<EngineShellRuntime>();
            await new StartEngineShell(shell).InitializeAsync(token);
            try
            {
                var registry = services.GetRequiredService<EngineServing>().Registry;
                Check(!registry.Contains(child.Identity.ArtifactId),
                    "the cold installed owner does not serve the unpublished artifact");
                registry.Add(new Workflow(child.Identity.ArtifactId, Wf.SetOutput("unrelated", "result", "replacement"),
                    definition: child.Identity.DefinitionId) { ExecutableSelection = "unrelated material" });
                var reads = await shell.ReadAsync(token);
                var ingress = await shell.IngressAsync(token);
                var release = await ingress.SendAsync(scope, new ActorCore.Target.Ref(childRef), "continue-protected-child",
                    NativeKinds.Resume, JsonSerializer.Serialize(new ResumeStimulus("release-protected-child")), cancellationToken: token);
                Check(release.Outcome == ActorCore.AdmissionOutcome.Accepted, "the exact committed child accepted its resume after restart");
                await WaitAsync(() => reads.GetAsync(scope, childRef, token),
                    item => item?.Header.Status == ActorCore.ActorStatus.Finished, token);
                Check(registry.Get(child.Identity.ArtifactId).ExecutableSelection == JsonSerializer.Serialize(material.Identity),
                    "the cold owner replaced the stale same-ID plan with the exact retained executable before resuming");
                await WaitAsync(() => reads.GetAsync(scope, parentRef, token), item => item?.Header.Status == ActorCore.ActorStatus.Finished, token);
                // The startup worker applies the shell's configured policy before it starts observing store changes.
                var retention = await WaitAsync(() => shell.ReadRetentionStatusAsync(token), status => status.State != "evaluating", token);
                Assert.Equal("disabled", retention.State);
                Assert.Equal(new ActorCore.ActorRetentionWindows(), retention.Effective);
                var foundationStore = await services.GetRequiredService<EngineShellStorage>().OpenAsync(token);
                await foundationStore.DeleteFinishedRunsAsync(services, scope, token);
                Assert.Null(await reads.GetAsync(scope, childRef, token));

                await using var runtimeScope = await services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
                var stores = runtimeScope.ServiceProvider;
                var pins = stores.GetRequiredService<IRuntimeExecutablePinStore>();
                await WaitAsync(() => pins.ReadOpenTailAsync(Scope, token), cursor => cursor is null, token);
                Check(!await stores.GetRequiredService<RuntimeDbContext>().EngineExecutablePins.AnyAsync(token),
                    "installed housekeeping released the exact retired birth's pin");
                // The slot still serves the child's activation, so its executable protection row (#6350) keeps the
                // material rooted after the birth's pin is gone; only a superseded and released row lets it go.
                Check(await stores.GetRequiredService<RuntimeDbContext>().IsHeldAsync(child.Identity.ArtifactId, token),
                    "the child's activation keeps its material rooted through the protection row once the pin is released");
            }
            finally { await StopAsync(shell); }
        }

        ServiceProvider OpenShell()
        {
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddLogging(builder => builder.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning));
            EngineRuntimeFixture.Add(services, provider, runtime);
            new WorkflowsRuntimeHostingFeature { Provider = provider, SqlitePath = path, ConnectionString = foundation }
                .ConfigureServices(services);
            new WorkflowsEngineFeature().ConfigureServices(services);
            new Elsa.Http.HttpFeature().ConfigureServices(services);
            new ActivitiesHttpFeature().ConfigureServices(services);
            Compiled.InstallActivities(services);
            new WorkflowsEngineFeature().PostConfigureServices(services);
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
                EngineServing.DefaultSlotName, "publish-" + identity.ArtifactId, WorkflowActivationSource.Publishing, 0), token);
            Assert.True(published.Succeeded, $"Publication of {identity.ArtifactId} failed. {published.Diagnostic}");
        }

        async Task RefuseReplacedIdentityAsync(IServiceProvider shellServices, EngineServing serving, IServiceProvider runtimeServices)
        {
            var old = ExecutableOf("reused-artifact-id", "reused-definition", WriteLine("first-body", Literal("text", "old")));
            var newRoot = WriteLine("replacement-body", Literal("text", "replacement"));
            var replacement = new WorkflowExecutable(old.Identity with { ArtifactHash = "different-full-hash" }, newRoot,
                old.CreatedAt, old.CompatibilityMetadata, old.IncidentStrategy);
            var material = runtimeServices.GetRequiredService<IWorkflowExecutableStore>();
            await material.SaveAsync(old, token);
            var selectedStart = EngineWorkflowActor.Start(NativeExecutionModel.Start(MapShipped(old)));
            Check(await material.DeleteAsync(old.Identity.ArtifactId, token), "old unreferenced material was removed before protection");
            await material.SaveAsync(replacement, token);
            var protector = new EngineExecutableProtection(shellServices.GetRequiredService<IServiceScopeFactory>(), Scope, scope,
                shellServices.GetRequiredService<EngineShellStorage>(), TimeProvider.System,
                shellServices.GetRequiredService<ILogger<EngineExecutableProtection>>());
            var unpublished = EngineWorkflowActor.Start(NativeExecutionModel.Start("unpublished"));
            Check(await protector.ProtectAsync([new(scope.Tenant, new(new string('B', 64)), unpublished.Type, unpublished.TypeData, "fixture-issuance")], token)
                == ChildBirthProtectionOutcome.Refused, "a child that names no published executable is refused");
            var decision = await protector.ProtectAsync([new(scope.Tenant, new(new string('A', 64)), selectedStart.Type,
                selectedStart.TypeData, "fixture-issuance")], token);
            Check(decision == ChildBirthProtectionOutcome.Refused &&
                !await runtimeServices.GetRequiredService<RuntimeDbContext>().IsPinnedAsync(replacement.Identity.ArtifactId, token),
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

    private static async Task StopAsync(EngineShellRuntime shell)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await new StopEngineShell(shell).TerminateAsync(stop.Token);
    }

    private static void Check(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }
}
