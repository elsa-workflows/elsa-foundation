using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Tests;
using Elsa.Workflows.Design.Tests.Infrastructure;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Engine.Serving.ActivationStrategies;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Configuration;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Diagnostics;
using Elsa.Persistence.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Options;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Triggers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Contract = Elsa.Actors.Core;
using Models = Elsa.Workflows.Engine.Core;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// The engine coordinator on the old runtime's in-memory slot authority, switch, projection stores and executable store.
/// It serves schedules and checks their claims; the schedule owner that applies them has its own tests.
/// </summary>
public sealed class EngineCoordinatorTests
{
    [Theory]
    [InlineData("Sequence", "missing-first")]
    [InlineData("Sequence", "missing-later")]
    [InlineData("Sequence", "omitted")]
    [InlineData("If", "untaken-unknown")]
    [InlineData("If", "untaken-cross-slot")]
    [InlineData("If", "untaken-missing-slot")]
    [InlineData("If", "omitted")]
    [InlineData("Switch", "untaken-unknown")]
    [InlineData("Switch", "selected-missing")]
    [InlineData("Switch", "default-orphan")]
    [InlineData("Parallel", "missing")]
    [InlineData("Parallel", "omitted")]
    [InlineData("For", "missing")]
    [InlineData("For", "omitted")]
    [InlineData("ForEach", "missing")]
    [InlineData("ForEach", "omitted")]
    [InlineData("While", "missing")]
    [InlineData("While", "omitted")]
    [InlineData("Do", "missing")]
    [InlineData("Do", "omitted")]
    public async Task Malformed_composite_layout_preserves_the_previously_served_version(string activity, string scenario)
    {
        var root = activity switch
        {
            "Sequence" => Node("owner", Types.Sequence,
                structure: Structure("elsa.sequence.structure", new
                {
                    activities = scenario switch
                    {
                        "missing-first" => new[] { "missing", "first" },
                        "missing-later" => new[] { "first", "missing" },
                        _ => new[] { "first" }
                    }
                }),
                slots: [Slot("Sequence.Activities", Line("second"), Line("first"))]),
            "If" => Node("owner", Types.If, [Literal("Condition", true, "Boolean")],
                structure: Structure("elsa.if.structure", new
                {
                    then = "then",
                    @else = scenario switch { "untaken-cross-slot" => "then", "omitted" => null, _ => "unknown" }
                }),
                slots: scenario == "untaken-missing-slot" ? [Slot("If.Then", Line("then"))]
                    : [Slot("If.Then", Line("then")), Slot("If.Else", Line("else"))]),
            "Switch" => Switch(),
            "Parallel" => Node("owner", "Elsa.Parallel",
                structure: Structure("elsa.parallel.structure", new
                {
                    branches = new[] { new { name = "one", activity = scenario == "missing" ? "unknown" : null } }
                }),
                slots: scenario == "omitted" ? [Slot("Parallel.Branch[one]", Line("body"))] : []),
            _ => Node("owner", "Elsa." + activity,
                structure: Structure("elsa." + activity.ToLowerInvariant() + ".structure", new { body = scenario == "missing" ? "unknown" : null }),
                slots: [Slot(activity + ".Body", Line("body"))])
        };
        var executable = ExecutableOf("orders@2", "orders", root);
        using var services = RegisteredParallelTests.Host.BuildServices();
        var registry = services.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        using var host = new Host();
        var old = await host.ActivateAsync(Orders("orders@1"), "orders-1");
        Assert.True(old.Succeeded);
        var activation = await host.ActivateAsync(executable, "orders-2", coordinator: host.NewCoordinator(host.Switch, activityRegistry: registry));

        Assert.False(activation.Succeeded);
        Assert.Equal(old.Slot.ActiveActivationId, activation.Slot.ActiveActivationId);
        Assert.Null(await host.ReferenceAsync("orders-2"));
        Assert.NotNull(await host.ReferenceAsync("orders-1"));
        AssertStarts(host.Serving, "orders", "orders@1", "in");
        Assert.False(host.Serving.Registry.Contains("orders@2"));

        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        var direct = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(executable, EngineHostCapabilities.All, null, activityRegistry: registry));
        var stored = await Assert.ThrowsAsync<NativeMappingRefusedException>(async () =>
            await NativeExecutableMapper.MapStoredAsync(store, registry, executable.Identity.ArtifactId));
        Assert.Equal("owner", direct.Node);
        Assert.Equal(direct.Reason, stored.Reason);
        Assert.Contains("child slots", direct.Reason, StringComparison.Ordinal);

        static ExecutableNode Line(string id) => WriteLine(id, Literal("text", id));

        ExecutableNode Switch()
        {
            var selected = scenario == "selected-missing" ? "unknown" : "selected";
            var slots = new List<ExecutableChildSlot>();
            if (selected == "selected") slots.Add(Slot("Switch.Case[Selected]", Line("selected")));
            if (scenario == "default-orphan") slots.Add(Slot("Switch.Default", Line("orphan")));
            return Node("owner", "Elsa.Switch", [Literal("Value", "Selected", "String")],
                Structure("elsa.switch.structure", new
                {
                    cases = new[]
                    {
                        new { match = "Selected", activity = selected },
                        new { match = "Untaken", activity = scenario == "untaken-unknown" ? "unknown" : null }
                    },
                    @default = (string?)null
                }, "2.0.0"), [.. slots], version: "4.2.0");
        }
    }

    /// <summary>A trigger observer, as Studio's workflow library is one: it records each refresh, and can fail.</summary>
    private sealed class RecordingObserver : IWorkflowTriggerIndexObserver
    {
        public List<string> Refreshes { get; } = [];
        public bool Fail { get; set; }
        public bool FailNext { get; set; }

        public ValueTask OnTriggersIndexedAsync(WorkflowTriggerIndexSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            if (Fail || FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("The workflow library is unavailable.");
            }
            Refreshes.Add($"{snapshot.DefinitionId} {snapshot.ArtifactId} {snapshot.RequiresProjectionRefresh} {snapshot.Bindings.Count}");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ScopedAccess(PersistenceScope scope) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(scope);
    }

    /// <summary>A switch that holds an activation's slot move until it is released, so another can start meanwhile.</summary>
    private sealed class GatedSwitch(IWorkflowActivationSwitch inner) : IWorkflowActivationSwitch
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task;
            return await inner.TryActivateAsync(request, cancellationToken);
        }

        public ValueTask<bool> TryRevertAsync(WorkflowActivationRevert revert, CancellationToken cancellationToken = default) => inner.TryRevertAsync(revert, cancellationToken);
        public ValueTask<WorkflowActivationTransition> TryDeactivateAsync(WorkflowDeactivationSlotRequest request, IReadOnlyCollection<string> alsoServing,
            CancellationToken cancellationToken = default) => inner.TryDeactivateAsync(request, alsoServing, cancellationToken);
        public ValueTask<bool> TryDiscardAsync(string activationId, CancellationToken cancellationToken = default) => inner.TryDiscardAsync(activationId, cancellationToken);
        public ValueTask<bool> TryRepairAsync(WorkflowActivationSlot slot, IReadOnlyCollection<string> alsoServing, CancellationToken cancellationToken = default) =>
            inner.TryRepairAsync(slot, alsoServing, cancellationToken);
    }

    /// <summary>A switch whose deactivation commits and then loses its answer, as a provider that drops its connection while committing does.</summary>
    private sealed class LosesDeactivationAnswer(IWorkflowActivationSwitch inner) : IWorkflowActivationSwitch
    {
        public ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default) =>
            inner.TryActivateAsync(request, cancellationToken);
        public ValueTask<bool> TryRevertAsync(WorkflowActivationRevert revert, CancellationToken cancellationToken = default) => inner.TryRevertAsync(revert, cancellationToken);

        public async ValueTask<WorkflowActivationTransition> TryDeactivateAsync(WorkflowDeactivationSlotRequest request, IReadOnlyCollection<string> alsoServing,
            CancellationToken cancellationToken = default)
        {
            await inner.TryDeactivateAsync(request, alsoServing, cancellationToken);
            throw new TimeoutException("The connection dropped after the commit.");
        }

        public ValueTask<bool> TryDiscardAsync(string activationId, CancellationToken cancellationToken = default) => inner.TryDiscardAsync(activationId, cancellationToken);
        public ValueTask<bool> TryRepairAsync(WorkflowActivationSlot slot, IReadOnlyCollection<string> alsoServing, CancellationToken cancellationToken = default) =>
            inner.TryRepairAsync(slot, alsoServing, cancellationToken);
    }

    /// <summary>A module's trigger index that fails to project one serving set, as its store being away would.</summary>
    private sealed class FailsOneProjection : Elsa.Activities.ITriggerIndex
    {
        public bool Fail { get; set; }
        public string KeyPrefix => "failing";
        public IReadOnlySet<string> ActivityTypes { get; } = new HashSet<string>(StringComparer.Ordinal);

        public Elsa.Activities.TriggerCheck Check(IReadOnlyList<Elsa.Activities.ServedTrigger> candidates,
            IReadOnlyList<Elsa.Activities.ServedTrigger> served) => new(new Dictionary<string, Elsa.Activities.TriggerStart>(), []);

        public ValueTask ApplyAsync(IReadOnlyList<Elsa.Activities.ServedTrigger> triggers, long generation, CancellationToken cancellationToken = default)
        {
            if (!Fail) return ValueTask.CompletedTask;
            Fail = false;
            throw new InvalidOperationException("The trigger index is unavailable.");
        }
    }

    /// <summary>An authority whose store hosts do not share, as SQLite is: it gives no snapshot for peers to refresh from.</summary>
    private sealed class UnsharedAuthority(IWorkflowActivationAuthority inner) : IWorkflowActivationAuthority
    {
        public ValueTask<WorkflowActivationSlot?> FindAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken = default) =>
            inner.FindAsync(workflowDefinitionId, slotName, cancellationToken);
        public ValueTask<IReadOnlyCollection<WorkflowActivationSlot>> ListByDefinitionAsync(string workflowDefinitionId, CancellationToken cancellationToken = default) =>
            inner.ListByDefinitionAsync(workflowDefinitionId, cancellationToken);
        public ValueTask<IReadOnlyCollection<WorkflowActivationSlot>> ListByDefinitionIdsAsync(IReadOnlyCollection<string> workflowDefinitionIds,
            CancellationToken cancellationToken = default) => inner.ListByDefinitionIdsAsync(workflowDefinitionIds, cancellationToken);
        public ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default) =>
            inner.TryActivateAsync(request, cancellationToken);
        public ValueTask<WorkflowActivationTransition> TryDeactivateAsync(string workflowDefinitionId, string slotName, WorkflowActivationSource source,
            long expectedRevision, DateTimeOffset updatedAt, CancellationToken cancellationToken = default) =>
            inner.TryDeactivateAsync(workflowDefinitionId, slotName, source, expectedRevision, updatedAt, cancellationToken);
    }

    /// <summary>A switch whose database is away: neither the operation nor what should undo it reaches the stores.</summary>
    private sealed class SwitchWithoutDatabase : IWorkflowActivationSwitch
    {
        public ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default) => throw new TimeoutException();
        public ValueTask<bool> TryRevertAsync(WorkflowActivationRevert revert, CancellationToken cancellationToken = default) => throw new TimeoutException();
        public ValueTask<WorkflowActivationTransition> TryDeactivateAsync(WorkflowDeactivationSlotRequest request, IReadOnlyCollection<string> alsoServing, CancellationToken cancellationToken = default) => throw new TimeoutException();
        public ValueTask<bool> TryDiscardAsync(string activationId, CancellationToken cancellationToken = default) => throw new TimeoutException();
        public ValueTask<bool> TryRepairAsync(WorkflowActivationSlot slot, IReadOnlyCollection<string> alsoServing, CancellationToken cancellationToken = default) => throw new TimeoutException();
    }

    private sealed class EventPublicationsWithoutDatabase : IEngineEventPublicationRegistration
    {
        public bool SupportsDurableMode => false;
        public void Validate(EngineServingPlan plan, WorkflowExecutableIdentity identity, WorkflowExecutableSourceReference reference, long revision,
            IReadOnlyList<WorkflowTriggerBinding> claims) { }
        public ValueTask<RuntimeEventPublication?> ReadAsync(string slotId, long revision, CancellationToken cancellationToken) => throw new TimeoutException();
        public ValueTask ApplyAsync(RuntimeEventPublication publication, CancellationToken cancellationToken) => throw new TimeoutException();
    }

    private sealed class AdoptingScheduleSwitch(InMemoryWorkflowTriggerBindingStore bindings) : IWorkflowActivationSwitch, IWorkflowScheduleAdoption
    {
        public ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<bool> TryRevertAsync(WorkflowActivationRevert revert, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<WorkflowActivationTransition> TryDeactivateAsync(WorkflowDeactivationSlotRequest request, IReadOnlyCollection<string> alsoServing, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<bool> TryDiscardAsync(string activationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<bool> TryRepairAsync(WorkflowActivationSlot slot, IReadOnlyCollection<string> alsoServing, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async ValueTask<bool> TryAdoptSchedulesAsync(WorkflowActivationSlot slot, WorkflowExecutableSourceReference source,
            IReadOnlyCollection<WorkflowTriggerBinding> claims, IReadOnlyCollection<string> alsoServing, CancellationToken cancellationToken = default)
        {
            var claim = Assert.Single(claims);
            Assert.Equal((slot.ActiveActivationId, slot.SlotId, source.ArtifactId, "tick"),
                (claim.ActivationId, claim.SlotId, claim.ArtifactId, claim.ExecutableNodeId));
            await bindings.DeleteByActivationAsync(slot.ActiveActivationId!, cancellationToken);
            await bindings.PrepareActivationAsync(slot.ActiveActivationId!, claims, cancellationToken);
            await bindings.ActivateAsync(slot.ActiveActivationId!, null, cancellationToken);
            return true;
        }
    }

    /// <summary>One host's stores, and a coordinator over them; <see cref="Restart"/> keeps the stores and starts a new host.</summary>
    private sealed class Host : IDisposable
    {
        public readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 11, 25, 9, 0, 0, TimeSpan.Zero));
        public readonly InMemoryWorkflowExecutableStore Executables = new();
        public readonly InMemoryWorkflowActivationAuthority Authority = new();
        public readonly InMemoryWorkflowTriggerBindingStore Bindings = new();
        public readonly InMemoryRecurringTriggerScheduleStore RecurringSchedules = new();
        public readonly InMemoryWorkflowExecutableSourceReferenceStore References;
        public readonly IWorkflowActivationSwitch Switch;
        private readonly ServiceProvider _services;
        private readonly IServiceScope _activation;
        public EngineServing Serving = null!;
        public EngineActivationCoordinator Coordinator = null!;
        public RecordingObserver Observer = null!;
        private readonly ActivationChannelOptions? _channels;
        private EngineHostCapabilities _capabilities;
        private readonly Elsa.Activities.ActivityRegistration[] _installed;

        /// <param name="capabilities">What the host's foundation runs; a workflow that needs more is refused where it is mapped.</param>
        public Host(ActivationChannelOptions? channels = null, EngineHostCapabilities? capabilities = null,
            params Elsa.Activities.ActivityRegistration[] installed)
        {
            _channels = channels;
            _installed = installed;
            _capabilities = capabilities ?? EngineHostCapabilities.All;
            References = new(Executables, Clock);
            var services = new ServiceCollection();
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton<IPersistenceAccessContextAccessor>(new ScopedAccess(new(PersistenceScope.DefaultValue)));
            services.AddSingleton<IWorkflowActivationAuthority>(Authority);
            services.AddSingleton<IWorkflowExecutableStore>(Executables);
            services.AddSingleton<IWorkflowExecutableSourceReferenceStore>(References);
            services.AddSingleton<IWorkflowTriggerBindingStore>(Bindings);
            services.AddSingleton<IRecurringTriggerScheduleStore>(RecurringSchedules);
            WorkflowPublicationDefaults.Add(services);
            _services = services.BuildServiceProvider(validateScopes: true);
            _activation = _services.CreateScope();
            Switch = _activation.ServiceProvider.GetRequiredService<IWorkflowActivationSwitch>();
            Restart();
        }

        public void Dispose()
        {
            _activation.Dispose();
            _services.Dispose();
        }

        /// <summary>A restart onto a host whose foundation runs <paramref name="capabilities"/>.</summary>
        public void Restart(EngineHostCapabilities capabilities)
        {
            _capabilities = capabilities;
            Restart();
        }

        public void Restart()
        {
            Serving = InstalledServing(_capabilities);
            Observer = new RecordingObserver();
            Coordinator = NewCoordinator(Switch);
        }

        /// <summary>Another coordinator over these stores and this host's serving state, as a second shell composes one.</summary>
        /// <param name="sharesPublications">Whether hosts share the store, so that this one refreshes what its peers published.</param>
        public EngineActivationCoordinator NewCoordinator(IWorkflowActivationSwitch activationSwitch,
            EngineServing? serving = null, bool sharesPublications = false, Elsa.Activities.IActivityRegistry? activityRegistry = null, bool useStandaloneMapper = false,
            IReadOnlyList<Elsa.Activities.ITriggerIndex>? triggerIndexes = null, PersistenceMode defaultMode = PersistenceMode.Balanced,
            IReadOnlyList<IWorkflowActivationStrategy>? strategies = null, IEngineEventPublicationRegistration? eventPublications = null) =>
            new(sharesPublications ? Authority : new UnsharedAuthority(Authority), activationSwitch, References,
                new WorkflowExecutableRootWriteLeaseManager(Executables, Options.Create(new WorkflowExecutableGarbageCollectionOptions()), Clock),
                Executables, Bindings, serving ?? Serving, Clock, RecurringSchedules, _channels, [Observer])
            {
                TriggerIndexes = triggerIndexes ?? [],
                EventPublications = eventPublications,
                PersistenceModes = new EnginePersistenceModeResolver(defaultMode),
                ActivationStrategies = new(strategies ?? [new SingletonStrategy(), new CorrelatedSingletonStrategy(), new CorrelationStrategy()]),
                ActivityRegistry = useStandaloneMapper ? null : activityRegistry ?? FixtureActivityRegistry((serving ?? Serving).Capabilities,
                    additional: _installed)
            };

        public async Task<WorkflowActivationResult> ActivateAsync(WorkflowExecutable executable, string activationId, string slot = EngineServing.DefaultSlotName,
            EngineActivationCoordinator? coordinator = null, string? versionId = null)
        {
            await Executables.SaveAsync(executable);
            var current = await Authority.FindAsync(executable.Identity.DefinitionId, slot);
            var identity = executable.Identity;
            var reference = new WorkflowExecutableSourceReference("candidate", identity.ArtifactId, "definition", identity.DefinitionId, "1",
                identity.DefinitionId, versionId ?? identity.DefinitionVersionId, identity.ArtifactVersion, Clock.GetUtcNow(), Clock.GetUtcNow(), WorkflowExecutableReferenceScope.Published);
            return await (coordinator ?? Coordinator).ActivateAsync(new WorkflowActivationCommand(executable, reference, slot, activationId, WorkflowActivationSource.Publishing,
                current?.Revision ?? 0));
        }

        public async Task<WorkflowActivationResult> DeactivateAsync(WorkflowExecutable executable, string slot = EngineServing.DefaultSlotName)
        {
            var current = await Authority.FindAsync(executable.Identity.DefinitionId, slot);
            return await Coordinator.DeactivateAsync(new WorkflowDeactivationCommand(executable, slot, WorkflowActivationSource.Publishing, current?.Revision ?? 0));
        }

        public Task<WorkflowExecutableSourceReference?> ReferenceAsync(string activationId) =>
            References.FindAsync(WorkflowActivationReferenceIdentity.Create(activationId)).AsTask();
    }

    /// <summary>The schedules a host serves. Its schedule owner sets and stops them from the claims the switch committed.</summary>
    private static string[] ServedSchedules(Host host) =>
        [.. host.Serving.Schedules.All.Select(schedule => $"{schedule.Key} {schedule.Kind}:{schedule.Value} {schedule.Workflow}")];

    /// <summary>An active slot whose schedule has no publication claim, which the coordinator never leaves behind.</summary>
    private static async Task<WorkflowActivationSlot> ActivateWithoutClaimsAsync(Host host, WorkflowExecutable executable, string activationId)
    {
        var identity = executable.Identity;
        var now = host.Clock.GetUtcNow();
        var slotId = WorkflowActivationSlotIdentity.Create(identity.DefinitionId, EngineServing.DefaultSlotName);
        await host.Executables.SaveAsync(executable);
        await host.References.SaveAsync(new(WorkflowActivationReferenceIdentity.Create(activationId), identity.ArtifactId, "definition",
            identity.DefinitionId, "1", identity.DefinitionId, identity.DefinitionVersionId, identity.ArtifactVersion,
            now, now, WorkflowExecutableReferenceScope.Published, ActivationId: activationId, SlotId: slotId));
        await host.Bindings.PrepareActivationAsync(activationId, []);
        await host.RecurringSchedules.PrepareActivationAsync(activationId, []);
        var activated = await host.Switch.TryActivateAsync(new(identity.DefinitionId, EngineServing.DefaultSlotName, activationId,
            WorkflowActivationSource.Publishing, 0, now));
        Assert.True(activated.Succeeded);
        return activated.Slot;
    }

    private static void AssertStarts(EngineServing serving, string path, string workflow, string node)
    {
        var start = serving.HttpStart("POST", path);
        Assert.Equal((workflow, node), (start?.Slot.Workflow.Id, start?.Node));
    }

    private static ExecutableNode HttpWorkflow(string path, string text) => Sequence("root",
        Node("in", Types.HttpEndpoint, [Literal("Path", path, "String"), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", true, "Boolean")]),
        Node("out", Types.WriteHttpResponse, [Literal("Body", text, "String")]));

    private static ExecutableNode TimerWorkflow(string interval) => Sequence("root",
        Node("tick", Types.Timer, [Literal("Interval", interval, "String")]),
        WriteLine("after", Literal("text", "ticked")));

    private static WorkflowExecutable Orders(string artifact, string text = "ok") => ExecutableOf(artifact, "orders", HttpWorkflow("orders", text));
    private static WorkflowExecutable Ticks(string artifact, string interval = "PT1M") => ExecutableOf(artifact, "ticks", TimerWorkflow(interval));

    [Fact]
    public async Task An_activation_serves_its_workflow_routes_and_schedules()
    {
        using var host = new Host();

        var http = await host.ActivateAsync(Orders("orders@1"), "orders-1");
        var timer = await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");

        Assert.Equal(WorkflowActivationOutcome.Activated, http.Outcome);
        Assert.Equal(WorkflowActivationOutcome.Activated, timer.Outcome);
        Assert.True(host.Serving.Registry.Contains("orders@1"));
        Assert.True(host.Serving.Registry.Contains("ticks@1"));
        Assert.Equal("orders", host.Serving.Registry.Get("orders@1").Definition);
        AssertStarts(host.Serving, "orders", "orders@1", "in");
        Assert.Equal("orders@1", host.Serving.ServedWorkflow("orders").Workflow?.Id);
        Assert.Equal(["schedule:ticks:tick interval:PT1M ticks@1"], ServedSchedules(host));
        Assert.Equal(WorkflowActivationProjectionState.Active, await host.Bindings.FindActivationStateAsync("orders-1"));
        Assert.Equal(WorkflowActivationProjectionState.Active, await host.RecurringSchedules.FindActivationStateAsync("ticks-1"));
        Assert.Empty(await host.Bindings.ListAllByActivationAsync("orders-1"));
        var claim = Assert.Single(await host.Bindings.ListAllByActivationAsync("ticks-1"));
        Assert.Equal(TriggerCardinality.ReservationOnly, claim.Cardinality);
        Assert.True(claim.IsActive);
        var scheduleKey = claim.Metadata[RuntimeScheduleControl.ScheduleKeyMetadata];
        Assert.Equal("schedule:ticks:tick", scheduleKey);
        Assert.Equal(RuntimeScheduleOccurrence.ReservationKey(scheduleKey), claim.StimulusHash);
        Assert.Empty(await host.Bindings.ListAllByStimulusAsync(claim.StimulusType, claim.StimulusHash));
    }

    [Theory]
    [InlineData(PersistenceMode.Ephemeral, PersistenceMode.Balanced)]
    [InlineData(null, PersistenceMode.Ephemeral)]
    public async Task A_schedule_that_starts_an_Ephemeral_workflow_is_refused_and_keeps_the_served_version(PersistenceMode? chosen, PersistenceMode hostDefault)
    {
        using var host = new Host();
        var served = await host.ActivateAsync(ExecutableOf("ticks@1", "ticks", HttpWorkflow("ticks", "ok")), "ticks-1");
        var ticks = Ticks("ticks@2");
        var ephemeral = new WorkflowExecutable(ticks.Identity, ticks.RootActivity, ticks.CreatedAt, ticks.CompatibilityMetadata,
            ticks.IncidentStrategy, ticks.InputContract, ticks.Dependencies, ticks.RuntimeRequirements, ticks.StorageDriverRequirements, chosen);

        var refused = await host.ActivateAsync(ephemeral, "ticks-2", coordinator: host.NewCoordinator(host.Switch, defaultMode: hostDefault));

        Assert.Equal(WorkflowActivationOutcome.Failed, refused.Outcome);
        Assert.Contains(NativeMappingRefusedException.PersistenceModeUnsupported, refused.Diagnostic, StringComparison.Ordinal);
        Assert.Contains("tick", refused.Diagnostic, StringComparison.Ordinal);
        Assert.Equal(served.Slot.ActiveActivationId, refused.Slot.ActiveActivationId);
        Assert.Empty(host.Serving.Schedules.All);
    }

    [Theory]
    [InlineData("Mine", null, "CorrelatedSingleton, Correlation, Singleton")]
    [InlineData("Singleton", PersistenceMode.Ephemeral, "Balanced or Durable")]
    [InlineData("CorrelatedSingleton", null, "Node 'tick'")]
    [InlineData("Correlation", null, "a schedule")]
    public async Task An_activation_strategy_that_would_not_hold_is_refused(string strategy, PersistenceMode? mode, string explanation)
    {
        using var host = new Host();

        var refused = await host.ActivateAsync(WithActivationStrategy(Ticks("ticks@1"), strategy, mode), "ticks-1");

        Assert.Equal(WorkflowActivationOutcome.Failed, refused.Outcome);
        Assert.Contains(explanation, refused.Diagnostic, StringComparison.Ordinal);
        Assert.Empty(host.Serving.Schedules.All);
    }

    [Fact]
    public async Task A_host_without_the_strategy_does_not_serve_the_workflow_until_a_version_without_it_replaces_it()
    {
        using var host = new Host();
        await host.ActivateAsync(WithActivationStrategy(Orders("orders@1"), "Singleton"), "orders-1");
        host.Restart();
        var other = host.NewCoordinator(host.Switch, strategies: []);

        var restored = Assert.Single(await other.ServeActiveSlotsAsync());

        Assert.False(restored.Succeeded);
        Assert.Contains("does not have the workflow's activation strategy 'Singleton'", restored.Diagnostic, StringComparison.Ordinal);
        Assert.Null(host.Serving.HttpStart("POST", "orders"));
        Assert.Equal(WorkflowActivationOutcome.Activated, (await host.ActivateAsync(Orders("orders@2"), "orders-2", coordinator: other)).Outcome);
    }

    [Fact]
    public async Task A_peer_without_the_strategy_does_not_take_over_the_publication()
    {
        using var host = new Host();
        var serving = InstalledServing();
        var peer = host.NewCoordinator(host.Switch, serving, sharesPublications: true, strategies: []);
        await host.ActivateAsync(WithActivationStrategy(Orders("orders@1"), "Singleton"), "orders-1");

        await peer.RefreshPeerPublicationsAsync(CancellationToken.None);

        Assert.Null(serving.HttpStart("POST", "orders"));
    }

    [Fact]
    public async Task A_failed_deactivation_on_a_host_without_the_strategy_does_not_serve_the_workflow_there()
    {
        using var host = new Host();
        var orders = WithActivationStrategy(Orders("orders@1"), "Singleton");
        await host.ActivateAsync(orders, "orders-1");
        host.Restart();
        host.Coordinator = host.NewCoordinator(host.Switch, strategies: []);
        host.Observer.Fail = true;

        var failed = await host.DeactivateAsync(orders);

        Assert.Equal("orders-1", failed.Slot.ActiveActivationId);
        Assert.Empty(host.Serving.Slots);
    }

    [Fact]
    public async Task A_schedule_activates_and_retires_through_publication_claims()
    {
        using var host = new Host();
        var first = await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        var second = await host.ActivateAsync(Ticks("ticks@2"), "ticks-2");
        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        var original = Assert.Single(await host.Bindings.ListAllByActivationAsync("ticks-1"));
        var replacement = Assert.Single(await host.Bindings.ListAllByActivationAsync("ticks-2"));
        Assert.False(original.IsActive);
        Assert.Equal(TriggerCardinality.ReservationOnly, replacement.Cardinality);
        var stimulus = original.Metadata[RuntimeScheduleControl.ScheduleStimulusMetadata];
        Assert.Equal(64, stimulus.Length);
        Assert.Equal(stimulus, replacement.Metadata[RuntimeScheduleControl.ScheduleStimulusMetadata]);
        Assert.Equal("ticks@2", Assert.Single(host.Serving.Schedules.All).Workflow);

        Assert.True((await host.DeactivateAsync(Ticks("ticks@2"))).Succeeded);
        Assert.Empty(host.Serving.Schedules.All);
        Assert.Empty(await host.Bindings.ListAllByActivationAsync("ticks-2"));
    }

    [Fact]
    public async Task A_republish_replaces_the_route_and_points_the_schedule_at_the_new_artifact()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1", "first"), "orders-1");
        await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");

        var orders = await host.ActivateAsync(Orders("orders@2", "second"), "orders-2");
        var ticks = await host.ActivateAsync(Ticks("ticks@2", "PT5M"), "ticks-2");

        Assert.Equal(WorkflowActivationOutcome.Activated, orders.Outcome);
        Assert.Equal("orders-1", orders.ReplacedActivationId);
        AssertStarts(host.Serving, "orders", "orders@2", "in");
        // The registry keeps the version instances may still run.
        Assert.True(host.Serving.Registry.Contains("orders@1"));
        Assert.Equal(WorkflowActivationOutcome.Activated, ticks.Outcome);
        Assert.Equal(["schedule:ticks:tick interval:PT5M ticks@2"], ServedSchedules(host));
        Assert.Equal("activation-replaced", (await host.ReferenceAsync("orders-1"))!.DeletedReason);
    }

    [Fact]
    public async Task A_mapping_refusal_fails_at_the_mapping_step_before_anything_is_minted()
    {
        using var host = new Host();
        var refused = ExecutableOf("bpmn@1", "bpmn", Sequence("root", Node("comp", Types.CompensationScope, structure: Structure("elsa.compensation-scope.structure", new { }))));

        var result = await host.ActivateAsync(refused, "bpmn-1");

        Assert.Equal((false, WorkflowActivationOutcome.Failed, WorkflowActivationStep.Mapping), (result.Succeeded, result.Outcome, result.FailedStep));
        Assert.StartsWith("activity-unsupported: Node 'comp'", result.Diagnostic, StringComparison.Ordinal);
        Assert.Null(await host.ReferenceAsync("bpmn-1"));
        Assert.Equal(WorkflowActivationProjectionState.Missing, await host.Bindings.FindActivationStateAsync("bpmn-1"));
        Assert.Null(result.Slot.ActiveActivationId);
        Assert.False(host.Serving.Registry.Contains("bpmn@1"));
    }

    [Fact]
    public async Task A_registered_start_callback_refusal_preserves_the_active_serving_slot()
    {
        using var host = new Host();
        var active = await host.ActivateAsync(Orders("orders@1"), "orders-1");
        Assert.Equal(WorkflowActivationOutcome.Activated, active.Outcome);

        var services = new ServiceCollection();
        Elsa.Activities.ActivityServiceCollectionExtensions.AddActivity<InstalledCompositeTests.PickActivity>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registrations = FixtureActivityRegistry(EngineHostCapabilities.All,
            additional: scope.ServiceProvider.GetServices<Elsa.Activities.ActivityRegistration>());
        var registry = new EngineActivityRegistry(registrations.All, [], scope.ServiceProvider);
        var coordinator = host.NewCoordinator(host.Switch, activityRegistry: registry);
        var replacement = ExecutableOf("orders@2", "orders",
            Node("picker", "Tests.Pick", descriptorType: Elsa.Activities.ActivityRegistry.CatalogConsumer,
                structure: Structure("tests.pick.structure", new { unrelated = "private-value" })));

        var refused = await host.ActivateAsync(replacement, "orders-2", coordinator: coordinator);

        Assert.False(refused.Succeeded);
        Assert.Equal(WorkflowActivationStep.Mapping, refused.FailedStep);
        Assert.StartsWith("activity-unsupported: Node 'picker'", refused.Diagnostic, StringComparison.Ordinal);
        Assert.Contains("could not describe its start children", refused.Diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain("private-value", refused.Diagnostic, StringComparison.Ordinal);
        Assert.Equal(active.Slot, refused.Slot);
        Assert.Null(await host.ReferenceAsync("orders-2"));
        AssertStarts(host.Serving, "orders", "orders@1", "in");
    }

    [Fact]
    public async Task A_route_another_definition_serves_refuses_the_publish()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1"), "orders-1");

        var clash = await host.ActivateAsync(ExecutableOf("copy@1", "copy", HttpWorkflow("orders", "copy")), "copy-1");

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.ServingCheck), (clash.Outcome, clash.FailedStep));
        Assert.StartsWith("Definitions 'orders' and 'copy' both start on POST /orders", clash.Diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain("@1", clash.Diagnostic, StringComparison.Ordinal);
        Assert.Null(await host.ReferenceAsync("copy-1"));
        AssertStarts(host.Serving, "orders", "orders@1", "in");
    }

    [Fact]
    public async Task A_timer_away_from_where_a_run_begins_refuses_the_publish()
    {
        using var host = new Host();
        var midway = ExecutableOf("late@1", "late", Sequence("root", WriteLine("first", Literal("text", "x")), Node("tick", Types.Timer, [Literal("Interval", "PT1M", "String")])));

        var result = await host.ActivateAsync(midway, "late-1");

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.ServingCheck), (result.Outcome, result.FailedStep));
        Assert.Contains("Use Delay for a wait", result.Diagnostic, StringComparison.Ordinal);
        Assert.Empty(host.Serving.Schedules.All);
    }

    [Fact]
    public async Task An_unchanged_artifact_is_already_active()
    {
        using var host = new Host();
        var first = await host.ActivateAsync(Orders("orders@1"), "orders-1");

        var again = await host.ActivateAsync(Orders("orders@1"), "orders-1b");

        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, again.Outcome);
        Assert.Equal(first.Slot.Revision, again.Slot.Revision);
        Assert.Null(await host.ReferenceAsync("orders-1b"));
    }

    [Fact]
    public async Task Another_version_with_the_same_artifact_replaces_the_active_one()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1"), "orders-1");

        var restored = await host.ActivateAsync(Orders("orders@1"), "orders-2", versionId: "restored");

        Assert.Equal((WorkflowActivationOutcome.Activated, "orders-1"), (restored.Outcome, restored.ReplacedActivationId));
        Assert.Equal("orders-2", restored.Slot.ActiveActivationId);
        Assert.NotNull((await host.ReferenceAsync("orders-1"))!.DeletedAt);
        Assert.NotNull(host.Serving.HttpStart("POST", "orders"));
    }

    [Fact]
    public async Task A_channel_the_shell_does_not_declare_is_refused()
    {
        using var host = new Host(new ActivationChannelOptions { AllowAdHocChannels = false, Channels = [new() { Name = EngineServing.DefaultSlotName }] });

        var preview = await host.ActivateAsync(Orders("orders@1"), "orders-1", slot: "preview");

        Assert.Equal((WorkflowActivationOutcome.ChannelNotAllowed, WorkflowActivationStep.ChannelValidation), (preview.Outcome, preview.FailedStep));
        Assert.Empty(host.Serving.Slots);
        Assert.Equal(WorkflowActivationOutcome.Activated, (await host.ActivateAsync(Orders("orders@1"), "orders-1")).Outcome);
    }

    [Fact]
    public async Task A_deactivation_stops_serving_the_schedule_and_the_route()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1"), "orders-1");
        await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");

        var ticks = await host.DeactivateAsync(Ticks("ticks@1"));
        var orders = await host.DeactivateAsync(Orders("orders@1"));

        Assert.Equal(WorkflowActivationOutcome.Deactivated, ticks.Outcome);
        Assert.Empty(host.Serving.Schedules.All);
        Assert.Empty(await host.Bindings.ListAllByActivationAsync("ticks-1"));
        Assert.Equal(WorkflowActivationOutcome.Deactivated, orders.Outcome);
        Assert.Null(host.Serving.HttpStart("POST", "orders"));
        Assert.Empty(host.Serving.Slots);
        Assert.Null(host.Serving.ServedWorkflow("orders").Workflow);
        Assert.True(host.Serving.Registry.Contains("ticks@1"));
    }

    [Fact]
    public async Task A_serving_failure_reverts_the_switch()
    {
        using var host = new Host();
        var index = new FailsOneProjection();
        host.Coordinator = host.NewCoordinator(host.Switch, triggerIndexes: [index]);
        var first = await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        index.Fail = true;

        var failed = await host.ActivateAsync(Ticks("ticks@2", "PT5M"), "ticks-2");

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.ProjectionActivation), (failed.Outcome, failed.FailedStep));
        Assert.Contains("unavailable", failed.Diagnostic, StringComparison.Ordinal);
        // The slot names the activation it served before, and so does this host.
        Assert.Equal("ticks-1", failed.Slot.ActiveActivationId);
        Assert.Equal("ticks@1", host.Serving.ServedWorkflow("ticks").Workflow?.Id);
        Assert.Equal(WorkflowActivationProjectionState.Active, await host.RecurringSchedules.FindActivationStateAsync("ticks-1"));
        Assert.NotEqual(WorkflowActivationProjectionState.Active, await host.RecurringSchedules.FindActivationStateAsync("ticks-2"));
        Assert.True(failed.Slot.Revision > first.Slot.Revision);
        // The host served the new version's schedule when the index failed; the compensation serves the previous one again.
        Assert.Null(failed.CompensationDiagnostic);
        Assert.Equal(["schedule:ticks:tick interval:PT1M ticks@1"], ServedSchedules(host));
    }

    [Fact]
    public async Task A_restart_serves_the_installed_version_and_refuses_an_unregistered_pin()
    {
        using var host = new Host(installed: [RegistrationOf<InstalledActivityTests.GetCustomer>()]);
        var custom = ExecutableOf("custom@1", "custom", InstalledActivityTests.Installed("producer"));
        Assert.Equal(WorkflowActivationOutcome.Activated, (await host.ActivateAsync(custom, "custom-1")).Outcome);

        host.Restart();
        var restored = Assert.Single(await host.Coordinator.ServeActiveSlotsAsync());
        var refused = await host.ActivateAsync(ExecutableOf("other@1", "other", InstalledActivityTests.Installed("producer", version: "2.0.0")), "other-1");

        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, restored.Outcome);
        Assert.True(host.Serving.Registry.Contains("custom@1"));
        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.Mapping), (refused.Outcome, refused.FailedStep));
    }

    [Fact]
    public async Task Ensure_serving_restores_a_missing_artifact_after_a_restart()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1"), "orders-1");
        await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");

        host.Restart();
        Assert.False(host.Serving.Registry.Contains("orders@1"));
        var orders = await host.Coordinator.EnsureServingAsync("orders", EngineServing.DefaultSlotName);
        var all = await host.Coordinator.ServeActiveSlotsAsync();

        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, orders.Outcome);
        Assert.All(all, result => Assert.Equal(WorkflowActivationOutcome.AlreadyActive, result.Outcome));
        Assert.Equal(2, all.Count);
        Assert.True(host.Serving.Registry.Contains("orders@1"));
        AssertStarts(host.Serving, "orders", "orders@1", "in");
        Assert.Equal(["schedule:ticks:tick interval:PT1M ticks@1"], ServedSchedules(host));
        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, (await host.Coordinator.EnsureServingAsync("ticks", EngineServing.DefaultSlotName)).Outcome);
    }

    [Fact]
    public async Task Peer_refresh_replaces_the_committed_route_and_preserves_older_artifacts()
    {
        using var host = new Host();
        var serving = InstalledServing(protectsRequestStarts: true);
        var peer = host.NewCoordinator(host.Switch, serving, sharesPublications: true);

        var first = await host.ActivateAsync(Orders("orders@1"), "orders-1");
        Assert.True(first.Succeeded);
        Assert.True(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));
        var initial = serving.HttpStart("POST", "orders")!.Value.Slot;
        Assert.Equal(first.Slot.Revision, initial.Revision);
        Assert.NotNull(initial.RequestPublication);
        Assert.False(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));

        var replacement = ExecutableOf("orders@2", "orders", HttpWorkflow("ordered", "second"));
        var second = await host.ActivateAsync(replacement, "orders-2");
        Assert.True(second.Succeeded);
        Assert.True(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));
        Assert.Null(serving.HttpStart("POST", "orders"));
        var updated = serving.HttpStart("POST", "ordered")!.Value.Slot;
        Assert.Equal((second.Slot.ActiveActivationId, second.Slot.Revision), (updated.ActivationId, updated.Revision));
        Assert.Equal("orders@2", updated.Workflow.Id);
        Assert.True(serving.Registry.Contains("orders@1"));

        Assert.True((await host.DeactivateAsync(replacement)).Succeeded);
        Assert.True(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));
        Assert.Null(serving.HttpStart("POST", "ordered"));
        Assert.True(serving.Registry.Contains("orders@2"));
    }

    /// <summary>Whether hosts run schedules is a choice of their features. The hosts of the Core image run none.</summary>
    [Fact]
    public async Task A_peer_that_runs_no_schedules_follows_what_another_host_publishes_and_unpublishes()
    {
        using var host = new Host(capabilities: new(Schedules: false));
        var serving = InstalledServing(new(Schedules: false));
        var peer = host.NewCoordinator(host.Switch, serving, sharesPublications: true);
        var orders = Orders("orders@1");

        // A start asks for a publication only where the host can refresh.
        Assert.True(peer.CanRefreshPeerPublications);
        Assert.True((await host.ActivateAsync(orders, "orders-1")).Succeeded);
        await peer.ServePeerPublicationAsync((await host.ReferenceAsync("orders-1"))!, CancellationToken.None);
        AssertStarts(serving, "orders", "orders@1", "in");

        Assert.True((await host.DeactivateAsync(orders)).Succeeded);
        Assert.True(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));
        Assert.Null(serving.HttpStart("POST", "orders"));
    }

    [Fact]
    public async Task A_peer_serves_a_publication_it_is_asked_for_and_keeps_what_it_serves_when_it_cannot()
    {
        using var host = new Host();
        var serving = InstalledServing();
        var peer = host.NewCoordinator(host.Switch, serving, sharesPublications: true, strategies: []);
        var orders = Orders("orders@1");
        await host.ActivateAsync(orders, "orders-1");
        await host.ActivateAsync(ExecutableOf("ship@1", "ship", HttpWorkflow("ship", "ok")), "ship-1");
        await ServeAsync("orders-1");
        AssertStarts(serving, "orders", "orders@1", "in");
        Assert.Null(serving.HttpStart("POST", "ship"));

        // The peer lacks the strategy of the first one. The second one took a route that the peer still serves.
        await host.ActivateAsync(WithActivationStrategy(ExecutableOf("single@1", "single", HttpWorkflow("single", "ok")), "Singleton"), "single-1");
        await host.DeactivateAsync(orders);
        await host.ActivateAsync(ExecutableOf("taken@1", "taken", HttpWorkflow("orders", "ok")), "taken-1");
        var generation = serving.Generation;
        await ServeAsync("single-1");
        await ServeAsync("taken-1");
        await ServeAsync("orders-1");
        Assert.Equal(generation, serving.Generation);

        Assert.True(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));
        AssertStarts(serving, "orders", "taken@1", "in");

        async Task ServeAsync(string activation) => await peer.ServePeerPublicationAsync((await host.ReferenceAsync(activation))!, CancellationToken.None);
    }

    [Fact]
    public async Task A_peer_can_publish_a_route_freed_since_its_last_refresh()
    {
        using var host = new Host();
        var serving = InstalledServing();
        var peer = host.NewCoordinator(host.Switch, serving, sharesPublications: true);
        var original = Orders("orders@1");
        Assert.True((await host.ActivateAsync(original, "orders-1")).Succeeded);
        Assert.True(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));
        Assert.True((await host.DeactivateAsync(original)).Succeeded);
        Assert.NotNull(serving.HttpStart("POST", "orders"));

        var replacement = ExecutableOf("reused@1", "reused", HttpWorkflow("orders", "new owner"));
        var published = await host.ActivateAsync(replacement, "reused-1", coordinator: peer);
        Assert.True(published.Succeeded);
        Assert.Equal("reused@1", serving.HttpStart("POST", "orders")!.Value.Slot.Workflow.Id);
    }

    [Fact]
    public async Task A_peer_refreshes_an_occupied_slot_before_checking_its_replacement()
    {
        using var host = new Host();
        var serving = InstalledServing();
        var peer = host.NewCoordinator(host.Switch, serving, sharesPublications: true);
        var original = Orders("orders@1");
        var originalShipment = ExecutableOf("ship@1", "ship", HttpWorkflow("ship", "first"));
        Assert.True((await host.ActivateAsync(original, "orders-1")).Succeeded);
        Assert.True((await host.ActivateAsync(originalShipment, "ship-1")).Succeeded);
        Assert.True(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));

        Assert.True((await host.DeactivateAsync(original)).Succeeded);
        var moved = ExecutableOf("ship@2", "ship", HttpWorkflow("orders", "moved"));
        Assert.True((await host.ActivateAsync(moved, "ship-2")).Succeeded);
        Assert.Equal("orders@1", serving.HttpStart("POST", "orders")!.Value.Slot.Workflow.Id);

        // Publishing completes the currently occupied slot before it tries to activate the candidate.
        Assert.True((await peer.EnsureServingAsync("ship", EngineServing.DefaultSlotName)).Succeeded);
        Assert.Equal("ship@2", serving.HttpStart("POST", "orders")!.Value.Slot.Workflow.Id);

        var later = ExecutableOf("ship@3", "ship", HttpWorkflow("ship", "final"));
        Assert.True((await host.ActivateAsync(later, "ship-3", coordinator: peer)).Succeeded);
        Assert.Equal("ship@3", serving.HttpStart("POST", "ship")!.Value.Slot.Workflow.Id);
        Assert.Null(serving.HttpStart("POST", "orders"));
    }

    [Fact]
    public async Task Startup_adopts_a_published_schedule_before_serving_its_existing_slot()
    {
        using var host = new Host();
        var previous = await ActivateWithoutClaimsAsync(host, Ticks("ticks@1"), "legacy-ticks");

        var coordinator = host.NewCoordinator(new AdoptingScheduleSwitch(host.Bindings));
        var restored = Assert.Single(await coordinator.ServeActiveSlotsAsync());

        Assert.True(restored.Succeeded);
        Assert.Equal(previous, restored.Slot);
        Assert.Equal("ticks@1", Assert.Single(host.Serving.Schedules.All).Workflow);
        Assert.True(Assert.Single(await host.Bindings.ListAllByActivationAsync("legacy-ticks")).IsActive);
    }

    [Fact]
    public async Task An_activation_after_a_restart_serves_the_slot_first()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1"), "orders-1");
        host.Restart();

        var again = await host.ActivateAsync(Orders("orders@1"), "orders-1b");

        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, again.Outcome);
        Assert.NotNull(host.Serving.HttpStart("POST", "orders"));
    }

    [Fact]
    public async Task A_dispatch_reaches_the_version_the_definition_serves()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1"), "orders-1");
        await host.ActivateAsync(Orders("orders@2"), "orders-2");

        Assert.Equal("orders@2", host.Serving.ServedWorkflow("orders").Workflow?.Id);
        Assert.Null(host.Serving.ServedWorkflow("unknown").Workflow);
        var options = new FixtureNativeOptions { ServedWorkflow = host.Serving.ServedWorkflow };
        Assert.Equal("orders@2", options.ServedWorkflow!("orders").Workflow?.Id);
    }

    // Spec 1255 FR-005: the default channel does not decide between two live versions.
    [Fact]
    public async Task A_definition_served_by_two_versions_is_ambiguous_even_when_one_is_the_default()
    {
        using var host = new Host();
        await host.ActivateAsync(ExecutableOf("reports@1", "reports", HttpWorkflow("reports-1", "stable")), "reports-1");
        await host.ActivateAsync(ExecutableOf("reports@2", "reports", HttpWorkflow("reports-2", "preview")), "reports-2", slot: "preview");

        AssertRefused(WorkflowTargetFault.Ambiguous("reports"), host.Serving.ServedWorkflow("reports"));
    }

    [Fact]
    public async Task A_definition_two_channels_serve_from_one_version_serves_that_version()
    {
        using var host = new Host();
        var reports = ExecutableOf("reports@1", "reports", WriteLine("write", Literal("text", "report")));
        await host.ActivateAsync(reports, "reports-a", slot: "a");
        await host.ActivateAsync(reports, "reports-b", slot: "b");

        Assert.Equal("reports@1", host.Serving.ServedWorkflow("reports").Workflow?.Id);
    }

    [Fact]
    public async Task A_definition_two_channels_serve_from_two_versions_is_ambiguous()
    {
        using var host = new Host();
        await host.ActivateAsync(ExecutableOf("reports-a@1", "reports", HttpWorkflow("reports-a", "a")), "reports-a", slot: "a");
        Assert.Equal("reports-a@1", host.Serving.ServedWorkflow("reports").Workflow?.Id);

        await host.ActivateAsync(ExecutableOf("reports-b@1", "reports", HttpWorkflow("reports-b", "b")), "reports-b", slot: "b");

        AssertRefused(WorkflowTargetFault.Ambiguous("reports"), host.Serving.ServedWorkflow("reports"));
        AssertRefused(WorkflowTargetFault.NotPublished("unknown"), host.Serving.ServedWorkflow("unknown"));
        AssertRefused(WorkflowTargetFault.NoId(), host.Serving.ServedWorkflow(""));
    }

    private static void AssertRefused(string message, Native.ServedDefinition answer)
    {
        Assert.Null(answer.Workflow);
        Assert.Equal(new Native.ActivityFault(WorkflowTargetFault.Code, message), answer.Refusal);
    }

    [Fact]
    public async Task Two_coordinators_over_one_serving_state_each_keep_the_others_slot()
    {
        using var host = new Host();
        var gated = new GatedSwitch(host.Switch);
        var first = host.NewCoordinator(gated);

        var ticks = host.ActivateAsync(Ticks("ticks@1"), "ticks-1", coordinator: first);
        await gated.Entered.Task;
        var orders = host.ActivateAsync(Orders("orders@1"), "orders-1");
        await Task.Delay(50);
        // The second waits for the first, which planned its change against the serving set it changes.
        Assert.False(orders.IsCompleted);
        gated.Release.SetResult();

        Assert.Equal(WorkflowActivationOutcome.Activated, (await ticks).Outcome);
        Assert.Equal(WorkflowActivationOutcome.Activated, (await orders).Outcome);
        Assert.Equal(["orders", "ticks"], host.Serving.Slots.Select(slot => slot.DefinitionId).Order());
        Assert.NotNull(host.Serving.HttpStart("POST", "orders"));
        Assert.Single(host.Serving.Schedules.All);
    }

    [Fact]
    public async Task A_deactivation_after_a_restart_releases_the_schedule_claim_of_the_slot()
    {
        using var host = new Host();
        await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        host.Restart();

        var result = await host.DeactivateAsync(Ticks("ticks@1"));

        Assert.Equal(WorkflowActivationOutcome.Deactivated, result.Outcome);
        Assert.Empty(await host.Bindings.ListAllByActivationAsync("ticks-1"));
    }

    /// <summary>Workflows with the same content share one stored executable, which names the first of them (#7277).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_workflow_that_shares_its_executable_is_unpublished_and_restored_on_its_own(bool restart)
    {
        using var host = new Host();
        var records = new InMemoryPublicationRecordStore();
        PublicationActivator Activator() => new(host.Coordinator, records, host.Authority, host.References, host.Clock);
        foreach (var definition in new[] { "first", "second" })
        {
            var executable = ExecutableOf("shared@1", definition, TimerWorkflow("PT1M"));
            await host.Executables.SaveAsync(executable);
            var identity = executable.Identity;
            var id = "publication-" + definition;
            var now = host.Clock.GetUtcNow();
            var slotId = WorkflowActivationSlotIdentity.Create(definition, EngineServing.DefaultSlotName);
            var reference = new WorkflowExecutableSourceReference(WorkflowActivationReferenceIdentity.Create(id), identity.ArtifactId, "definition", definition, "1",
                definition, identity.DefinitionVersionId, identity.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published, ActivationId: id, SlotId: slotId);
            var published = await Activator().ActivateAsync(new(new(id, slotId, definition, identity.DefinitionVersionId, identity.ArtifactId,
                reference.SourceReferenceId, 0, PublicationStatus.Candidate, now, null, null, null, EngineServing.DefaultSlotName), executable, reference));
            Assert.True(published.Succeeded, published.Failure?.Message);
        }
        Assert.Equal("first", (await host.Executables.FindAsync("shared@1"))!.Identity.DefinitionId);
        if (restart) host.Restart();

        var unpublished = await PublicationSlots.Unpublisher(host.Authority, host.Coordinator, records, host.Executables, host.References, new InMemoryDistributedLockProvider(), host.Clock)
            .UnpublishAsync("second", EngineServing.DefaultSlotName, CancellationToken.None);

        Assert.Null(unpublished.ActiveActivationId);
        Assert.Empty(await host.Bindings.ListAllByActivationAsync("publication-second"));
        Assert.True(Assert.Single(await host.Bindings.ListAllByActivationAsync("publication-first")).IsActive);
        Assert.NotNull((await host.ReferenceAsync("publication-second"))!.DeletedAt);
        Assert.Equal("publication-first", (await host.Authority.FindAsync("first", EngineServing.DefaultSlotName))!.ActiveActivationId);
        Assert.Null((await host.ReferenceAsync("publication-first"))!.DeletedAt);

        if (restart) host.Restart();
        var restored = await PublicationSlots.Restorer(host.Authority, records, Activator(), host.Executables, host.References, new EveryVersionStore("second"), new InMemoryDistributedLockProvider(), host.Clock)
            .RestoreAsync("second", EngineServing.DefaultSlotName, CancellationToken.None);

        Assert.Equal("shared@1", host.Serving.ServedWorkflow("second").Workflow?.Id);
        Assert.Equal("second", (await host.ReferenceAsync(restored.ActiveActivationId!))!.DefinitionId);
        Assert.Equal("second", Assert.Single(await host.Bindings.ListAllByActivationAsync(restored.ActiveActivationId!)).DefinitionId);
    }

    /// <summary>The default coordinator stamps a scope on the source of a shared executable; an engine host can restore that publication.</summary>
    [Fact]
    public async Task A_publication_with_a_scoped_source_is_activated_with_a_source_of_its_own()
    {
        using var host = new Host();
        var executable = ExecutableOf("shared@1", "first", TimerWorkflow("PT1M"));
        await host.Executables.SaveAsync(executable);
        var now = host.Clock.GetUtcNow();
        var reference = new WorkflowExecutableSourceReference("candidate", "shared@1", "definition", "second", "1", "second",
            executable.Identity.DefinitionVersionId, executable.Identity.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published)
        {
            PublicationScope = new PersistenceScope(PersistenceScope.DefaultValue)
        };

        var activated = await host.Coordinator.ActivateMaterialAsync(new("second", (await host.Executables.FindMaterialAsync("shared@1"))!, reference,
            EngineServing.DefaultSlotName, "second-1", WorkflowActivationSource.Publishing, 0));

        Assert.Equal(WorkflowActivationOutcome.Activated, activated.Outcome);
        Assert.Null((await host.ReferenceAsync("second-1"))!.PublicationScope);
    }

    [Fact]
    public async Task A_publish_or_unpublish_that_the_database_interrupts_leaves_what_was_published_and_can_be_repeated()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1"), "orders-1");
        host.Coordinator = host.NewCoordinator(new SwitchWithoutDatabase());

        await Assert.ThrowsAsync<TimeoutException>(() => host.ActivateAsync(Orders("orders@2", "changed"), "orders-2"));
        await Assert.ThrowsAsync<TimeoutException>(() => host.DeactivateAsync(Orders("orders@1")));

        AssertStarts(host.Serving, "orders", "orders@1", "in");
        Assert.True((await host.ReferenceAsync("orders-1"))!.IsLive(host.Clock.GetUtcNow()));
        Assert.False((await host.ReferenceAsync("orders-2"))!.IsLive(host.Clock.GetUtcNow()));

        host.Coordinator = host.NewCoordinator(host.Switch);
        Assert.Equal(WorkflowActivationOutcome.Activated, (await host.ActivateAsync(Orders("orders@2", "changed"), "orders-2")).Outcome);
        Assert.True((await host.ReferenceAsync("orders-2"))!.IsLive(host.Clock.GetUtcNow()));
        Assert.Equal(WorkflowActivationOutcome.Deactivated, (await host.DeactivateAsync(Orders("orders@2", "changed"))).Outcome);
        Assert.False((await host.ReferenceAsync("orders-2"))!.IsLive(host.Clock.GetUtcNow()));
    }

    [Fact]
    public async Task A_publish_or_unpublish_that_the_database_interrupts_after_its_commit_can_be_repeated()
    {
        using var host = new Host();
        var interrupted = host.NewCoordinator(host.Switch, eventPublications: new EventPublicationsWithoutDatabase());
        host.Coordinator = interrupted;

        await Assert.ThrowsAsync<TimeoutException>(() => host.ActivateAsync(Orders("orders@1"), "orders-1"));

        host.Coordinator = host.NewCoordinator(host.Switch);
        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, (await host.ActivateAsync(Orders("orders@1"), "orders-2")).Outcome);
        AssertStarts(host.Serving, "orders", "orders@1", "in");

        host.Coordinator = interrupted;
        await Assert.ThrowsAsync<TimeoutException>(() => host.DeactivateAsync(Orders("orders@1")));

        host.Coordinator = host.NewCoordinator(host.Switch);
        Assert.Equal(WorkflowActivationOutcome.AlreadyInactive, (await host.Coordinator.EnsureServingAsync("orders", EngineServing.DefaultSlotName)).Outcome);
        Assert.Empty(host.Serving.Slots);
    }

    [Fact]
    public async Task A_deactivation_whose_answer_is_lost_is_finished_as_one_that_committed()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1"), "orders-1");
        await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        host.Observer.Refreshes.Clear();
        host.Coordinator = host.NewCoordinator(new LosesDeactivationAnswer(host.Switch));

        var ticks = await host.DeactivateAsync(Ticks("ticks@1"));
        var orders = await host.DeactivateAsync(Orders("orders@1"));

        Assert.Equal(WorkflowActivationOutcome.Deactivated, ticks.Outcome);
        Assert.Null(ticks.Slot.ActiveActivationId);
        Assert.Empty(host.Serving.Schedules.All);
        Assert.Equal(WorkflowActivationOutcome.Deactivated, orders.Outcome);
        Assert.Null(host.Serving.HttpStart("POST", "orders"));
        Assert.Empty(host.Serving.Slots);
        Assert.Equal(["ticks ticks@1 True 0", "orders orders@1 True 0"], host.Observer.Refreshes);
    }

    [Fact]
    public async Task Ensure_serving_an_empty_slot_drops_what_this_host_still_serves_for_it()
    {
        using var host = new Host();
        var ticks = await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        // The slot is emptied past this host, as a deactivation whose finish was lost leaves it.
        var emptied = await host.Switch.TryDeactivateAsync(new("ticks", EngineServing.DefaultSlotName, WorkflowActivationSource.Publishing, ticks.Slot.Revision,
            host.Clock.GetUtcNow()), []);
        Assert.True(emptied.Succeeded);

        var result = await host.Coordinator.EnsureServingAsync("ticks", EngineServing.DefaultSlotName);

        Assert.Equal(WorkflowActivationOutcome.AlreadyInactive, result.Outcome);
        Assert.Empty(host.Serving.Slots);
        Assert.Empty(host.Serving.Schedules.All);
    }

    [Fact]
    public async Task The_trigger_observers_refresh_after_each_activation_and_deactivation()
    {
        using var host = new Host();

        await host.ActivateAsync(Orders("orders@1"), "orders-1");
        await host.ActivateAsync(Orders("orders@2"), "orders-2");
        await host.DeactivateAsync(Orders("orders@2"));

        Assert.Equal(["orders orders@1 True 0", "orders orders@2 True 0", "orders orders@2 True 0"], host.Observer.Refreshes);
    }

    [Fact]
    public async Task An_observer_failure_after_an_activation_reverts_it()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1"), "orders-1");
        host.Observer.Fail = true;

        var failed = await host.ActivateAsync(Orders("orders@2"), "orders-2");

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.TriggerObserverNotification), (failed.Outcome, failed.FailedStep));
        Assert.Equal("orders-1", failed.Slot.ActiveActivationId);
        AssertStarts(host.Serving, "orders", "orders@1", "in");
        Assert.Equal("orders@1", host.Serving.ServedWorkflow("orders").Workflow?.Id);
    }

    [Fact]
    public async Task The_http_module_rechecks_and_projects_a_route_when_activation_reverts()
    {
        using var services = EngineHttpServedRequestTests.ModuleServices();
        var index = services.GetRequiredKeyedService<Elsa.Activities.ITriggerIndex>(Elsa.Activities.TriggerReach.Request);
        Assert.Same(services.GetRequiredService<Elsa.Activities.ITriggerIndex>(), index);
        var serving = new EngineServing(null, null, [index]);
        using var host = new Host();
        var coordinator = host.NewCoordinator(host.Switch, serving: serving, triggerIndexes: [index]);
        var old = await host.ActivateAsync(Orders("orders@1"), "orders-1", coordinator: coordinator);
        Assert.True(old.Succeeded, old.Diagnostic);
        var original = Assert.Single(EngineActivationCoordinator.DescribeTriggers(serving.Find(old.Slot.SlotId)!.Workflow,
            index.ActivityTypes, slot: serving.Find(old.Slot.SlotId)));
        host.Observer.Fail = true;

        var failed = await host.ActivateAsync(Orders("orders@2"), "orders-2", coordinator: coordinator);

        Assert.Equal(WorkflowActivationStep.TriggerObserverNotification, failed.FailedStep);
        Assert.Equal(old.Slot.ActiveActivationId, failed.Slot.ActiveActivationId);
        Assert.True(failed.Slot.Revision > old.Slot.Revision);
        var restored = serving.Find(old.Slot.SlotId)!;
        Assert.Equal("orders@1", restored.Workflow.Id);
        var trigger = Assert.Single(EngineActivationCoordinator.DescribeTriggers(restored.Workflow, index.ActivityTypes, slot: restored));
        Assert.Equal(original.Start!.Key, trigger.Start!.Key);
        Assert.NotEqual(original.ServedStart, trigger.ServedStart);
        Assert.Null(serving.ResolveRequestStart(original.ServedStart!, original.Start.Key));
        Assert.Equal(restored, serving.ResolveRequestStart(trigger.ServedStart!, trigger.Start.Key)?.Slot);
    }

    [Fact]
    public async Task An_observer_failure_after_a_deactivation_switches_it_back_on()
    {
        using var host = new Host();
        await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        var claim = Assert.Single(await host.Bindings.ListAllByActivationAsync("ticks-1"));
        host.Observer.Fail = true;

        var failed = await host.DeactivateAsync(Ticks("ticks@1"));

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.TriggerObserverNotification), (failed.Outcome, failed.FailedStep));
        Assert.Equal("ticks-1", failed.Slot.ActiveActivationId);
        Assert.Equal("ticks@1", host.Serving.ServedWorkflow("ticks").Workflow?.Id);
        Assert.Equal(claim, Assert.Single(await host.Bindings.ListAllByActivationAsync("ticks-1")));
    }

    [Fact]
    public async Task A_failed_deactivation_restores_every_prepared_claim()
    {
        using var host = new Host();
        var executable = Ticks("ticks@1");
        var identity = executable.Identity;
        var activationSwitch = host.Switch;

        const string activation = "ticks-1";
        const string channel = EngineServing.DefaultSlotName;
        const string scheduleKey = "schedule:ticks:tick";
        var slotId = WorkflowActivationSlotIdentity.Create(identity.DefinitionId, channel);
        var now = host.Clock.GetUtcNow();
        await host.Executables.SaveAsync(executable);
        await host.References.SaveAsync(new(WorkflowActivationReferenceIdentity.Create(activation), identity.ArtifactId, "definition",
            identity.DefinitionId, "1", identity.DefinitionId, identity.DefinitionVersionId, identity.ArtifactVersion,
            now, now, WorkflowExecutableReferenceScope.Published, ActivationId: activation, SlotId: slotId));
        WorkflowTriggerBinding Claim(string type, string hash, Dictionary<string, string> metadata) => new(
            WorkflowTriggerBinding.BuildId(activation, identity.ArtifactId, "tick", hash), identity.ArtifactId,
            identity.DefinitionId, identity.ArtifactVersion, identity.ArtifactHash, "tick", type, hash, null,
            metadata, now, activation, slotId, TriggerCardinality.ReservationOnly, false);
        WorkflowTriggerBinding[] claims =
        [
            Claim(RuntimeScheduleOccurrence.ReservationType, RuntimeScheduleOccurrence.ReservationKey(scheduleKey),
                new()
                {
                    [RuntimeScheduleControl.ScheduleKeyMetadata] = scheduleKey,
                    [RuntimeScheduleControl.ScheduleStimulusMetadata] = new string('5', 64)
                }),
            Claim("unrelated", "unrelated:identity", new() { ["owner"] = "other" })
        ];
        await host.Bindings.PrepareActivationAsync(activation, claims);
        await host.RecurringSchedules.PrepareActivationAsync(activation, []);
        var initial = await activationSwitch.TryActivateAsync(new(identity.DefinitionId, channel, activation, WorkflowActivationSource.Publishing, 0, now));
        Assert.True(initial.Succeeded);
        Assert.True((await host.Coordinator.EnsureServingAsync(identity.DefinitionId, channel)).Succeeded);
        host.Observer.FailNext = true;
        var failed = await host.DeactivateAsync(executable);

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.TriggerObserverNotification), (failed.Outcome, failed.FailedStep));
        Assert.Equal((activation, initial.Slot.Revision + 2), (failed.Slot.ActiveActivationId, failed.Slot.Revision));
        Assert.Null(failed.CompensationDiagnostic);
        Assert.Equal(identity.ArtifactId, host.Serving.ServedWorkflow(identity.DefinitionId).Workflow?.Id);
        var restored = await host.Bindings.ListAllByActivationAsync(activation);
        Assert.Equal(claims.Select(claim => claim with { IsActive = true }).OrderBy(claim => claim.TriggerBindingId),
            restored.OrderBy(claim => claim.TriggerBindingId));

    }

    [Fact]
    public async Task A_schedule_without_its_publication_claim_is_not_served()
    {
        using var host = new Host();
        await ActivateWithoutClaimsAsync(host, Ticks("ticks@1"), "ticks-1");

        var result = Assert.Single(await host.Coordinator.ServeActiveSlotsAsync());

        Assert.False(result.Succeeded);
        Assert.Contains("need publication claims", result.Diagnostic, StringComparison.Ordinal);
        Assert.Empty(host.Serving.Schedules.All);

        host.Observer.Fail = true;
        var failedDeactivation = await host.DeactivateAsync(Ticks("ticks@1"));
        Assert.Equal("ticks-1", failedDeactivation.Slot.ActiveActivationId);
        Assert.Contains("need publication claims", failedDeactivation.CompensationDiagnostic, StringComparison.Ordinal);
        Assert.Empty(host.Serving.Schedules.All);
    }

    [Fact]
    public async Task A_definition_serves_one_scheduled_channel()
    {
        using var host = new Host();
        await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");

        var second = await host.ActivateAsync(Ticks("ticks@2", "PT5M"), "ticks-preview", slot: "preview");

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.ServingCheck), (second.Outcome, second.FailedStep));
        Assert.Contains("Definition 'ticks'", second.Diagnostic, StringComparison.Ordinal);
        Assert.Contains("publish the scheduled definition to one channel", second.Diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_that_runs_no_schedules_refuses_a_timer_where_it_maps_it()
    {
        using var host = new Host(capabilities: new(Schedules: false));

        var timer = await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        var http = await host.ActivateAsync(Orders("orders@1"), "orders-1");

        // Refused before anything is minted: no reference, and the slot never moved.
        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.Mapping), (timer.Outcome, timer.FailedStep));
        Assert.Equal($"{NativeMappingRefusedException.ActivityUnsupported}: Node 'tick': Timer triggers are unavailable on this host. Choose another workflow start.", timer.Diagnostic);
        Assert.Null(timer.Slot.ActiveActivationId);
        Assert.Null(await host.ReferenceAsync("ticks-1"));
        Assert.Null(host.Serving.ServedWorkflow("ticks").Workflow);
        Assert.Equal(WorkflowActivationOutcome.Activated, http.Outcome);
        // Unpublishing works on a host that runs no schedules.
        Assert.True((await host.DeactivateAsync(Orders("orders@1"))).Succeeded);
    }

    private static WorkflowExecutable Waits(string artifact, string text) => ExecutableOf(artifact, "waits", Sequence("root",
        Node("delay", Types.Delay, [Literal("Duration", "00:00:05", "TimeSpan")]),
        SetOutput("done", "Result", Literal("value", text, "String"))));

    /// <summary>The Native model of a host over its serving state, loading what its registry lacks from the host's executable store.</summary>
    private static Native.NativeExecutionModel ModelOf(Host host) => new(host.Serving.Registry, new FixtureNativeOptions
    {
        ResolveWorkflow = (workflow, token) => NativeExecutableMapper.MapStoredAsync(host.Executables, host.Coordinator.ActivityRegistry!, workflow, token),
    });

    [Fact]
    public async Task A_registered_leaf_without_background_cannot_activate_or_reopen_with_background_placement()
    {
        var services = new ServiceCollection();
        Elsa.Activities.ActivityServiceCollectionExtensions.AddActivity<InstalledCompositeTests.LeafActivity>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var registration = Assert.Single(registry.All);
        Assert.Null(registration.Descriptor.Background);

        var activity = registration.Descriptor;
        var descriptor = new RuntimeActivityDescriptor(Elsa.Activities.ActivityRegistry.CatalogConsumer, "1",
            System.Text.Json.JsonSerializer.SerializeToElement(activity));
        var background = ExecutableOf("leaf@1", "leaf", new ExecutableNode("leaf", "leaf", activity.Type, activity.Version,
            descriptor, new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(),
            new Dictionary<string, string>(), ActivityExecutionPlacement.Background));
        using var host = new Host();
        var coordinator = host.NewCoordinator(host.Switch, activityRegistry: registry);

        var rejected = await host.ActivateAsync(background, "leaf-background", coordinator: coordinator);

        Assert.False(rejected.Succeeded);
        Assert.Equal(WorkflowActivationStep.Mapping, rejected.FailedStep);
        Assert.Contains("[Background]", rejected.Diagnostic, StringComparison.Ordinal);
        Assert.Null(rejected.Slot.ActiveActivationId);
        Assert.Null(await host.ReferenceAsync("leaf-background"));
        Assert.False(host.Serving.Registry.Contains(background.Identity.ArtifactId));
        var reopened = await Assert.ThrowsAsync<NativeMappingRefusedException>(async () =>
            await NativeExecutableMapper.MapStoredAsync(host.Executables, registry, background.Identity.ArtifactId));
        Assert.Equal("leaf", reopened.Node);
        Assert.Contains("[Background]", reopened.Reason, StringComparison.Ordinal);

        var inline = ExecutableOf("leaf@2", "leaf", new ExecutableNode("leaf", "leaf", activity.Type, activity.Version,
            descriptor, new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(),
            new Dictionary<string, string>()));
        Assert.True((await host.ActivateAsync(inline, "leaf-inline", coordinator: coordinator)).Succeeded);
        Assert.False((await NativeExecutableMapper.MapStoredAsync(host.Executables, registry, inline.Identity.ArtifactId))!.Root.Background);
    }

    [Theory]
    [InlineData("1.0.0", true)]
    [InlineData("1.1.0", true)]
    [InlineData("1.1.0", false)]
    public async Task A_pinned_registered_worker_cannot_be_replaced_by_an_inline_leaf(string replacementVersion, bool typed)
    {
        var services = new ServiceCollection();
        Elsa.Activities.ActivityServiceCollectionExtensions.AddActivity<InstalledCredentialAndBackgroundTests.TimeoutByProperty>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var original = Assert.Single(scope.ServiceProvider.GetRequiredService<Elsa.Activities.IActivityRegistry>().All);
        var pinned = original.Descriptor with { Result = typed ? original.Descriptor.Result : null };
        var executable = RegisteredWorkerArtifact(pinned);
        Assert.Equal(ActivityExecutionPlacement.Inline, executable.RootActivity.ExecutionPlacement);
        var drift = new Elsa.Activities.ActivityRegistry([new(pinned with { Version = replacementVersion, Background = null }, original.Create)]);
        using var host = new Host();
        var coordinator = host.NewCoordinator(host.Switch, activityRegistry: drift);

        var refused = await host.ActivateAsync(executable, "worker-missing", coordinator: coordinator);

        Assert.False(refused.Succeeded);
        Assert.Equal(WorkflowActivationStep.Mapping, refused.FailedStep);
        Assert.Contains("pinned background placement", refused.Diagnostic, StringComparison.Ordinal);
        Assert.Null(await host.ReferenceAsync("worker-missing"));
        Assert.False(host.Serving.Registry.Contains(executable.Identity.ArtifactId));

        var previousRegistry = new Elsa.Activities.ActivityRegistry([new(pinned, original.Create)]);
        var previous = host.NewCoordinator(host.Switch, activityRegistry: previousRegistry);
        Assert.True((await host.ActivateAsync(executable, "worker-original", coordinator: previous)).Succeeded);
        var originalWorkflow = (await NativeExecutableMapper.MapStoredAsync(host.Executables, previousRegistry, executable.Identity.ArtifactId))!;
        var queued = await NativeTurn.StartAsync(new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(originalWorkflow), new FixtureNativeOptions()), originalWorkflow);
        Assert.Single(queued.Jobs);

        host.Restart();
        var cold = host.NewCoordinator(host.Switch, activityRegistry: drift);
        var restored = Assert.Single(await cold.ServeActiveSlotsAsync());
        Assert.Equal(WorkflowActivationStep.ActivityRegistration, restored.FailedStep);
        Assert.False(host.Serving.Registry.Contains(executable.Identity.ArtifactId));
        var read = await Assert.ThrowsAsync<NativeMappingRefusedException>(async () =>
            await NativeExecutableMapper.MapStoredAsync(host.Executables, drift, executable.Identity.ArtifactId));
        Assert.Equal("worker", read.Node);
        Assert.Contains("pinned background placement", read.Reason, StringComparison.Ordinal);

        var calls = 0;
        var model = ReloadWorker(host, drift, (call, token) =>
        {
            calls++;
            return new(new Native.Transition(Native.TransitionKind.Complete));
        });
        var rejectedJob = await Assert.ThrowsAsync<NativeMappingRefusedException>(() => queued.FinishJobsAsync(model));
        Assert.Contains("pinned background placement", rejectedJob.Reason, StringComparison.Ordinal);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task A_pinned_registered_worker_reopens_with_its_queued_job_on_a_compatible_upgrade()
    {
        var services = new ServiceCollection();
        Elsa.Activities.ActivityServiceCollectionExtensions.AddActivity<InstalledCredentialAndBackgroundTests.TimeoutByProperty>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var original = Assert.Single(scope.ServiceProvider.GetRequiredService<Elsa.Activities.IActivityRegistry>().All);
        using var host = new Host();
        var executable = RegisteredWorkerArtifact(original.Descriptor);
        await host.Executables.SaveAsync(executable);
        var before = (await NativeExecutableMapper.MapStoredAsync(host.Executables,
            scope.ServiceProvider.GetRequiredService<Elsa.Activities.IActivityRegistry>(), executable.Identity.ArtifactId))!;
        var queued = await NativeTurn.StartAsync(new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(before), new FixtureNativeOptions()), before);
        var arguments = System.Text.Json.JsonSerializer.Deserialize<Native.BackgroundArgs>(Assert.Single(queued.Jobs).Arguments!)!;
        Assert.Equal(1_000, arguments.TimeLimit);

        var upgraded = new Elsa.Activities.ActivityRegistry([new(original.Descriptor with { Version = "1.1.0" }, original.Create)]);
        var coordinator = host.NewCoordinator(host.Switch, activityRegistry: upgraded);
        Assert.True((await host.ActivateAsync(executable, "compatible-worker", coordinator: coordinator)).Succeeded);
        var calls = 0;
        var invoker = new RegisteredLeafInvocation();
        var reopened = ReloadWorker(host, upgraded, (call, token) =>
        {
            calls++;
            Assert.Equal(arguments.EffectKey, call.EffectKey);
            return invoker.RunAsync(scope.ServiceProvider, call, token);
        });
        var completed = await queued.FinishJobsAsync(reopened);

        Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
        Assert.Equal(1, calls);
    }

    private static WorkflowExecutable RegisteredWorkerArtifact(Elsa.Activities.ActivityDescriptor activity)
    {
        const string consumer = Elsa.Activities.ActivityRegistry.CatalogConsumer;
        var payload = System.Text.Json.JsonSerializer.SerializeToElement(activity, Elsa.Serialization.Core.JsonBaseline.Options);
        var contract = activity.Result is null ? null : new ActivityContract(activity.Type, activity.Version, consumer, payload,
            [new("timeout", "Timeout", new ValueTypeDescriptor("String"), false, true, false, null, ActivityValuePolicy.Default)],
            new ActivityResultContract(new ValueTypeDescriptor("String"), true, ActivityValuePolicy.Default, []), activity.Outcomes,
            new ActivityActivationRequirement(consumer, activity.Type), Elsa.Activities.SideEffectProfile.External, supportsBackgroundExecution: true);
        return ExecutableOf("worker@1", "worker", new ExecutableNode("worker", "worker", activity.Type, activity.Version,
            consumer, payload, new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), activityContract: contract));
    }

    private static Native.NativeExecutionModel ReloadWorker(Host host, Elsa.Activities.IActivityRegistry registry,
        Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>> worker) =>
        new(new Native.WorkflowRegistry(), new FixtureNativeOptions
        {
            ResolveWorkflow = async (id, token) => NativeExecutableMapper.MapForRun(
                (await host.Executables.FindAsync(id, token))!, EngineHostCapabilities.All, definition: null, activityRegistry: registry),
            RunRegisteredLeaf = worker
        });

    [Fact]
    public async Task A_compiled_leaf_cannot_activate_or_reopen_without_an_installed_registration()
    {
        using var host = new Host();
        var executable = ExecutableOf("leaf@1", "leaf", WriteLine("write", Literal("text", "must not run")));
        var coordinator = host.NewCoordinator(host.Switch, useStandaloneMapper: true);

        var rejected = await host.ActivateAsync(executable, "leaf-1", coordinator: coordinator);

        Assert.False(rejected.Succeeded);
        Assert.Equal(WorkflowActivationStep.Mapping, rejected.FailedStep);
        Assert.Null(rejected.Slot.ActiveActivationId);
        Assert.Null(await host.ReferenceAsync("leaf-1"));
        Assert.False(host.Serving.Registry.Contains(executable.Identity.ArtifactId));

        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        var refused = await Assert.ThrowsAsync<NativeMappingRefusedException>(async () =>
            await NativeExecutableMapper.MapStoredAsync(store, executable.Identity.ArtifactId));
        Assert.Equal("write", refused.Node);
        Assert.True(refused.IsRegistrationRefusal);
        Assert.Contains("Elsa.WriteLine", refused.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_public_coordinator_and_resolver_require_a_registration_for_a_module_composite()
    {
        using var host = new Host();
        var standalone = host.NewCoordinator(host.Switch, useStandaloneMapper: true);
        var rejected = await host.ActivateAsync(Waits("waits@1", "previous"), "waits-1", coordinator: standalone);
        Assert.False(rejected.Succeeded);
        Assert.Equal(WorkflowActivationStep.Mapping, rejected.FailedStep);
        Assert.Contains("Install a compatible registration for composite Elsa.Sequence", rejected.Diagnostic, StringComparison.Ordinal);
        await Assert.ThrowsAsync<NativeMappingRefusedException>(() => NativeExecutableMapper.MapStoredAsync(host.Executables, "waits@1").AsTask());

        using var services = RegisteredParallelTests.Host.BuildServices();
        var registry = services.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var registered = host.NewCoordinator(host.Switch, activityRegistry: registry);
        var activated = await host.ActivateAsync(Waits("waits@1", "previous"), "waits-1", coordinator: registered);
        Assert.Equal(WorkflowActivationOutcome.Activated, activated.Outcome);
        var resolved = await NativeExecutableMapper.MapStoredAsync(host.Executables, registry, "waits@1");
        Assert.NotNull(resolved);
        Assert.Equal(typeof(Native.HostedComposite), resolved.Root.Type);
        Assert.Equal(["delay", "done"], resolved.Root.Children.Select(child => child.Id));
        Assert.Null(await NativeExecutableMapper.MapStoredAsync(host.Executables, "absent"));

        var provided = new Elsa.Activities.ActivityRegistry([]);
        var exact = host.NewCoordinator(host.Switch, activityRegistry: provided);
        var refused = await host.ActivateAsync(Waits("waits@2", "later"), "waits-2", coordinator: exact);
        Assert.False(refused.Succeeded);
        Assert.Equal(WorkflowActivationStep.Mapping, refused.FailedStep);
        Assert.Contains("Install a compatible registration", refused.Diagnostic, StringComparison.Ordinal);
        Assert.Equal(activated.Slot.ActiveActivationId, refused.Slot.ActiveActivationId);
    }

    [Fact]
    public async Task Instances_in_flight_continue_after_a_restart_on_the_served_version_and_on_an_older_one()
    {
        using var host = new Host();
        await host.ActivateAsync(Waits("waits@1", "first"), "waits-1");
        var older = await NativeTurn.StartAsync(ModelOf(host), host.Serving.Registry.Get("waits@1"));
        await host.ActivateAsync(Waits("waits@2", "second"), "waits-2");
        var served = await NativeTurn.StartAsync(ModelOf(host), host.Serving.Registry.Get("waits@2"));
        Assert.Equal((Contract.ActorStatus.Running, Contract.ActorStatus.Running), (older.Status, served.Status));

        host.Restart();
        await host.Coordinator.ServeActiveSlotsAsync();
        Assert.True(host.Serving.Registry.Contains("waits@2"));
        Assert.False(host.Serving.Registry.Contains("waits@1"));

        // Each delay's timer comes due on the restarted host: each instance runs on to its end, on the version it started on.
        var model = ModelOf(host);
        var olderNext = await older.ResumeAsync(model);
        var servedNext = await served.ResumeAsync(model);

        Assert.Equal((Contract.ActorStatus.Finished, Contract.ActorStatus.Finished), (olderNext.Status, servedNext.Status));
        Assert.Equal("first", olderNext.Output?["Result"]?.GetValue<string>());
        Assert.Equal("second", servedNext.Output?["Result"]?.GetValue<string>());
        // The older version joined the registry, and serves nothing: its definition's route and Dispatch reach the served one.
        Assert.True(host.Serving.Registry.Contains("waits@1"));
        Assert.Equal("waits@2", host.Serving.ServedWorkflow("waits").Workflow?.Id);
    }

    [Theory]
    [InlineData(false, "No workflow 'waits@1'.")]
    [InlineData(true, "The exact executable selected for this workflow is unavailable.")]
    public async Task A_turn_of_a_workflow_the_host_has_no_artifact_for_faults(bool selected, string diagnostic)
    {
        using var host = new Host();
        await host.ActivateAsync(Waits("waits@1", "first"), "waits-1");
        var served = host.Serving.Registry.Get("waits@1");
        var workflow = selected ? served : new Native.Workflow(served.Id, served.Root, served.Variables, served.Definition);
        var turn = await NativeTurn.StartAsync(ModelOf(host), workflow);

        // Another host, whose store never held the artifact.
        using var other = new Host();
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => turn.ResumeAsync(ModelOf(other)));

        Assert.Equal(diagnostic, missing.Message);
    }

    [Fact]
    public void The_engine_trigger_extractor_reports_no_triggers()
    {
        IWorkflowTriggerBindingExtractor extractor = new EngineTriggerBindingExtractor();
        var executable = Orders("orders@1");

        Assert.Empty(extractor.Extract(executable));
        Assert.Empty(extractor.Evaluate(executable).NodeOutcomes);
    }

    private const string DelayUnavailable = "Delay is unavailable on this host. Wait for an event or an HTTP request instead.";

    private static WorkflowExecutable Pauses(string artifact) => ExecutableOf(artifact, "pauses", Sequence("root",
        Node("pause", Types.Delay, [Literal("Duration", "00:00:05", "TimeSpan")], displayName: "Wait a moment"),
        WriteLine("after", Literal("text", "after"))));

    private static WorkflowExecutable Dispatches(string artifact, bool wait) => ExecutableOf(artifact, "dispatches", Sequence("root",
        Node("call", Types.Dispatch, [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("WaitForCompletion", wait, "Boolean")])));

    [Fact]
    public async Task A_host_without_timers_refuses_a_delay_where_it_maps_it()
    {
        using var host = new Host(capabilities: new(Timers: false));

        var refused = await host.ActivateAsync(Pauses("pauses@1"), "pauses-1");

        // The refusal names the node by its display name, as every mapping refusal does.
        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.Mapping), (refused.Outcome, refused.FailedStep));
        Assert.Equal($"{NativeMappingRefusedException.ActivityUnsupported}: Node 'Wait a moment' (pause): {DelayUnavailable}",
            refused.Diagnostic);
        Assert.Null(refused.Slot.ActiveActivationId);
        Assert.Null(await host.ReferenceAsync("pauses-1"));
        Assert.False(host.Serving.Registry.Contains("pauses@1"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_host_without_child_workflows_refuses_a_dispatch_waited_or_not(bool wait)
    {
        using var host = new Host(capabilities: new(Children: false));

        var refused = await host.ActivateAsync(Dispatches("dispatches@1", wait), "dispatches-1");

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.Mapping), (refused.Outcome, refused.FailedStep));
        Assert.Equal($"{NativeMappingRefusedException.ActivityUnsupported}: Node 'call': Dispatch Workflow is unavailable on this host. Start the other workflow from an event or an HTTP endpoint.", refused.Diagnostic);
        Assert.Null(refused.Slot.ActiveActivationId);
    }

    [Fact]
    public async Task A_host_with_timers_and_child_workflows_serves_both()
    {
        using var host = new Host();

        Assert.Equal(WorkflowActivationOutcome.Activated, (await host.ActivateAsync(Pauses("pauses@1"), "pauses-1")).Outcome);
        Assert.Equal(WorkflowActivationOutcome.Activated, (await host.ActivateAsync(Dispatches("dispatches@1", true), "dispatches-1")).Outcome);
    }

    [Fact]
    public async Task A_restart_on_a_host_without_timers_does_not_serve_a_delay_published_before()
    {
        using var host = new Host();
        await host.ActivateAsync(Pauses("pauses@1"), "pauses-1");

        host.Restart(new EngineHostCapabilities(Timers: false));
        var served = Assert.Single(await host.Coordinator.ServeActiveSlotsAsync());

        Assert.False(served.Succeeded);
        Assert.Equal(WorkflowActivationStep.ActivityRegistration, served.FailedStep);
        Assert.Contains(DelayUnavailable, served.Diagnostic, StringComparison.Ordinal);
        Assert.False(host.Serving.Registry.Contains("pauses@1"));

        var replacement = await host.ActivateAsync(ExecutableOf("pauses@2", "pauses", WriteLine("line", Literal("text", "Can run"))), "pauses-2");
        Assert.Equal(WorkflowActivationOutcome.Activated, replacement.Outcome);
        Assert.Equal("pauses-1", replacement.ReplacedActivationId);
        Assert.Equal("pauses@2", host.Serving.ServedWorkflow("pauses").Workflow?.Id);
    }

    // A start route only, as an edge that serves no wait routes takes it.
    private static WorkflowExecutable Approvals(string artifact) => ExecutableOf(artifact, "approvals", Sequence("root",
        Node("in", Types.HttpEndpoint, [Literal("Path", "approvals/{id}", "String"), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", true, "Boolean")]),
        Node("out", Types.WriteHttpResponse, [Literal("Body", "approved", "String")])));

    // A start route and a wait route after it.
    private static WorkflowExecutable Decisions(string artifact) => ExecutableOf(artifact, "decisions", Sequence("root",
        Node("in", Types.HttpEndpoint, [Literal("Path", "approvals/{id}", "String"), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", true, "Boolean")]),
        Node("wait", Types.HttpEndpoint, [Literal("Path", "decisions", "String"), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", false, "Boolean")],
            displayName: "Wait for the decision"),
        Node("out", Types.WriteHttpResponse, [Literal("Body", "decided", "String")])));

    private static readonly EngineHostCapabilities StartRoutesOnly = new(RequestWaits: false);
    private const string WaitUnavailable = "An HTTP Endpoint that waits for a request doesn't run on this host yet";

    [Fact]
    public async Task A_host_whose_edge_serves_no_wait_routes_refuses_a_waiting_http_endpoint()
    {
        using var host = new Host(capabilities: StartRoutesOnly);

        var refused = await host.ActivateAsync(Decisions("decisions@1"), "decisions-1");

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.ServingCheck), (refused.Outcome, refused.FailedStep));
        Assert.StartsWith($"Definition 'decisions', endpoint 'wait': {WaitUnavailable}", refused.Diagnostic, StringComparison.Ordinal);
        Assert.Null(refused.Slot.ActiveActivationId);
        Assert.True((await host.ActivateAsync(Approvals("approvals@1"), "approvals-1")).Succeeded);
    }

    [Fact]
    public async Task A_host_whose_edge_serves_no_wait_routes_refuses_an_http_endpoint_at_the_start_that_may_not_start_a_run()
    {
        using var host = new Host(capabilities: StartRoutesOnly);
        var waitsFirst = ExecutableOf("waits-first@1", "waits-first", Sequence("root",
            Node("in", Types.HttpEndpoint, [Literal("Path", "waits-first", "String"), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", false, "Boolean")]),
            Node("out", Types.WriteHttpResponse, [Literal("Body", "no", "String")])));

        var refused = await host.ActivateAsync(waitsFirst, "waits-first-1");

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.ServingCheck), (refused.Outcome, refused.FailedStep));
        Assert.StartsWith($"Definition 'waits-first', endpoint 'in': {WaitUnavailable}", refused.Diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_published_wait_needs_a_literal_template_and_cannot_claim_a_start_shape()
    {
        using var host = new Host();
        Assert.True((await host.ActivateAsync(Approvals("approvals@1"), "approvals-1")).Succeeded);
        var computed = ExecutableOf("computed@1", "computed", Sequence("root", Node("wait", Types.HttpEndpoint,
            [Expression("Path", "JavaScript", "'computed'", "String"), Literal("CanStartWorkflow", false)])));

        var unmappable = await host.ActivateAsync(computed, "computed-1");

        Assert.Equal(WorkflowActivationStep.ServingCheck, unmappable.FailedStep);
        Assert.Contains("Path must be a literal", unmappable.Diagnostic, StringComparison.Ordinal);

        var conflicting = ExecutableOf("conflicting@1", "conflicting", Sequence("root", Node("wait", Types.HttpEndpoint,
            [Literal("Path", "approvals/{key}"), Literal("SupportedMethods", new[] { "POST" }),
                Literal("RouteValues", new Dictionary<string, string> { ["key"] = "A-7" })])));

        var refused = await host.ActivateAsync(conflicting, "conflicting-1");

        Assert.False(refused.Succeeded);
        Assert.Contains("are a start and a wait", refused.Diagnostic, StringComparison.Ordinal);
        AssertStarts(host.Serving, "approvals/{id}", "approvals@1", "in");
    }
}
