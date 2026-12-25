using Elsa.Workflows.Publishing.Api.Handlers;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.KernelHost.ActivationStrategies;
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
using Kernel.WorkflowActor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Elsa.Workflows.Runtime.KernelHost.TestSupport;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Models = Kernel.Model.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// The kernel coordinator on the old runtime's in-memory slot authority, switch, projection stores and executable store, with
/// a recording schedule host in place of the schedule actors (the Sim's schedule checks run the actor itself).
/// </summary>
public sealed class KernelCoordinatorTests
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
        Assert.True(host.Serving.Routes().TryStart("POST", "orders", out var served) && served == ("orders@1", "in"));
        Assert.False(host.Serving.Registry.Contains("orders@2"));

        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        var direct = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry));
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

    private sealed class RecordingSchedules : IScheduleActors
    {
        public bool RequiresPublicationClaims { get; set; } = true;
        public List<string> Calls { get; } = [];
        public string? FailSet { get; set; }

        public ValueTask SetAsync(string key, long revision, RecurringSchedule schedule, string startKey, CancellationToken cancellationToken = default)
        {
            if (FailSet == key)
            {
                // It fails once: the compensation that follows reaches it.
                FailSet = null;
                throw new InvalidOperationException($"The schedule actor '{key}' is unavailable.");
            }
            Calls.Add($"set {key} {revision} {schedule.Kind}:{schedule.Value}");
            return ValueTask.CompletedTask;
        }

        public ValueTask StopAsync(string key, long revision, CancellationToken cancellationToken = default)
        {
            Calls.Add($"stop {key} {revision}");
            return ValueTask.CompletedTask;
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
        public ValueTask<bool> TryDiscardAsync(WorkflowExecutableSourceReference reference, CancellationToken cancellationToken = default) => inner.TryDiscardAsync(reference, cancellationToken);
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

        public ValueTask<bool> TryDiscardAsync(WorkflowExecutableSourceReference reference, CancellationToken cancellationToken = default) => inner.TryDiscardAsync(reference, cancellationToken);
        public ValueTask<bool> TryRepairAsync(WorkflowActivationSlot slot, IReadOnlyCollection<string> alsoServing, CancellationToken cancellationToken = default) =>
            inner.TryRepairAsync(slot, alsoServing, cancellationToken);
    }

    private sealed class AdoptingScheduleSwitch(InMemoryWorkflowTriggerBindingStore bindings) : IWorkflowActivationSwitch, IWorkflowScheduleAdoption
    {
        public ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<bool> TryRevertAsync(WorkflowActivationRevert revert, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<WorkflowActivationTransition> TryDeactivateAsync(WorkflowDeactivationSlotRequest request, IReadOnlyCollection<string> alsoServing, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<bool> TryDiscardAsync(WorkflowExecutableSourceReference reference, CancellationToken cancellationToken = default) => throw new NotSupportedException();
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
        public KernelServing Serving = null!;
        public RecordingSchedules Schedules = null!;
        public KernelActivationCoordinator Coordinator = null!;
        public RecordingObserver Observer = null!;
        private readonly ActivationChannelOptions? _channels;
        private KernelHostCapabilities _capabilities;
        private readonly Elsa.Activities.ActivityRegistration[] _installed;

        /// <param name="capabilities">What the host's foundation runs; a workflow that needs more is refused where it is mapped.</param>
        public Host(ActivationChannelOptions? channels = null, KernelHostCapabilities? capabilities = null,
            params Elsa.Activities.ActivityRegistration[] installed)
        {
            _channels = channels;
            _installed = installed;
            _capabilities = capabilities ?? KernelHostCapabilities.All;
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
        public void Restart(KernelHostCapabilities capabilities)
        {
            _capabilities = capabilities;
            Restart();
        }

        public void Restart()
        {
            Serving = new KernelServing(_capabilities).WithPrototypeHttp().WithPrototypeSchedules(
                expression => expression == "0 * * * * *" ? null : "not a cron expression this host reads");
            Schedules = new RecordingSchedules();
            Observer = new RecordingObserver();
            Coordinator = NewCoordinator(Switch);
        }

        /// <summary>Another coordinator over these stores and this host's serving state, as a second shell composes one.</summary>
        public KernelActivationCoordinator NewCoordinator(IWorkflowActivationSwitch activationSwitch, IScheduleActors? schedules = null,
            KernelServing? serving = null, Elsa.Activities.IActivityRegistry? activityRegistry = null, bool useStandaloneMapper = false,
            IReadOnlyList<Elsa.Activities.ITriggerIndex>? triggerIndexes = null, PersistenceMode defaultMode = PersistenceMode.Balanced,
            IReadOnlyList<IWorkflowActivationStrategy>? strategies = null) =>
            new(Authority, activationSwitch, References,
                new WorkflowExecutableRootWriteLeaseManager(Executables, Options.Create(new WorkflowExecutableGarbageCollectionOptions()), Clock),
                Executables, Bindings, serving ?? Serving, schedules ?? Schedules, Clock, RecurringSchedules, _channels, [Observer])
            {
                TriggerIndexes = triggerIndexes ?? [],
                PersistenceModes = new KernelPersistenceModeResolver(defaultMode),
                ActivationStrategies = new(strategies ?? [new SingletonStrategy(), new CorrelatedSingletonStrategy(), new CorrelationStrategy()]),
                ActivityRegistry = useStandaloneMapper ? null : activityRegistry ?? FixtureActivityRegistry((serving ?? Serving).Capabilities,
                    additional: _installed)
            };

        public async Task<WorkflowActivationResult> ActivateAsync(WorkflowExecutable executable, string activationId, string slot = KernelServing.DefaultSlotName,
            KernelActivationCoordinator? coordinator = null)
        {
            await Executables.SaveAsync(executable);
            var current = await Authority.FindAsync(executable.Identity.DefinitionId, slot);
            var identity = executable.Identity;
            var reference = new WorkflowExecutableSourceReference("candidate", identity.ArtifactId, "definition", identity.DefinitionId, "1",
                identity.DefinitionId, identity.DefinitionVersionId, identity.ArtifactVersion, Clock.GetUtcNow(), Clock.GetUtcNow(), WorkflowExecutableReferenceScope.Published);
            return await (coordinator ?? Coordinator).ActivateAsync(new WorkflowActivationCommand(executable, reference, slot, activationId, WorkflowActivationSource.Publishing,
                current?.Revision ?? 0));
        }

        public async Task<WorkflowActivationResult> DeactivateAsync(WorkflowExecutable executable, string slot = KernelServing.DefaultSlotName)
        {
            var current = await Authority.FindAsync(executable.Identity.DefinitionId, slot);
            return await Coordinator.DeactivateAsync(new WorkflowDeactivationCommand(executable, slot, WorkflowActivationSource.Publishing, current?.Revision ?? 0));
        }

        public Task<WorkflowExecutableSourceReference?> ReferenceAsync(string activationId) =>
            References.FindAsync(WorkflowActivationReferenceIdentity.Create(activationId)).AsTask();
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
        Assert.True(host.Serving.Routes().TryStart("POST", "orders", out var route) && route == ("orders@1", "in"));
        Assert.Equal("orders@1", host.Serving.ServedWorkflow("orders").Workflow?.Id);
        Assert.Equal([$"set schedule:ticks:tick {timer.Slot.Revision} interval:PT1M"], host.Schedules.Calls);
        Assert.Equal(WorkflowActivationProjectionState.Active, await host.Bindings.FindActivationStateAsync("orders-1"));
        Assert.Equal(WorkflowActivationProjectionState.Active, await host.RecurringSchedules.FindActivationStateAsync("ticks-1"));
        Assert.Empty(await host.Bindings.ListAllByActivationAsync("orders-1"));
        var claim = Assert.Single(await host.Bindings.ListAllByActivationAsync("ticks-1"));
        Assert.Equal(TriggerCardinality.ReservationOnly, claim.Cardinality);
        Assert.True(claim.IsActive);
        // A custom direct adapter can reserve the logical schedule without a bound Foundation clock.
        Assert.Equal(RuntimeKernelScheduleControl.ScheduleKeyMetadata, Assert.Single(claim.Metadata).Key);
        var scheduleKey = claim.Metadata[RuntimeKernelScheduleControl.ScheduleKeyMetadata];
        Assert.Equal("schedule:ticks:tick", scheduleKey);
        Assert.Equal(RuntimeKernelScheduleOccurrence.ReservationKey(scheduleKey), claim.StimulusHash);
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
            ticks.InputContract, ticks.Dependencies, ticks.RuntimeRequirements, ticks.StorageDriverRequirements, ticks.IncidentStrategy, chosen);

        var refused = await host.ActivateAsync(ephemeral, "ticks-2", coordinator: host.NewCoordinator(host.Switch, defaultMode: hostDefault));

        Assert.Equal(WorkflowActivationOutcome.Failed, refused.Outcome);
        Assert.Contains(NativeMappingRefusedException.PersistenceModeUnsupported, refused.Diagnostic, StringComparison.Ordinal);
        Assert.Contains("tick", refused.Diagnostic, StringComparison.Ordinal);
        Assert.Equal(served.Slot.ActiveActivationId, refused.Slot.ActiveActivationId);
        Assert.Empty(host.Schedules.Calls);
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
        Assert.Empty(host.Schedules.Calls);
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
        Assert.False(host.Serving.Routes().TryStart("POST", "orders", out _));
        Assert.Equal(WorkflowActivationOutcome.Activated, (await host.ActivateAsync(Orders("orders@2"), "orders-2", coordinator: other)).Outcome);
    }

    [Fact]
    public async Task A_peer_without_the_strategy_does_not_take_over_the_publication()
    {
        using var host = new Host();
        var serving = new KernelServing().WithPrototypeHttp();
        var peer = host.NewCoordinator(host.Switch, new RuntimeManagedScheduleActors(), serving, strategies: []);
        await host.ActivateAsync(WithActivationStrategy(Orders("orders@1"), "Singleton"), "orders-1");

        await peer.RefreshPeerPublicationsAsync(CancellationToken.None);

        Assert.Null(serving.MatchHttp("POST", "orders"));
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
    public async Task A_managed_schedule_activates_and_retires_through_publication_claims()
    {
        using var host = new Host();
        host.Coordinator = host.NewCoordinator(host.Switch, new RuntimeManagedScheduleActors());

        var first = await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        var second = await host.ActivateAsync(Ticks("ticks@2"), "ticks-2");
        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        var original = Assert.Single(await host.Bindings.ListAllByActivationAsync("ticks-1"));
        var replacement = Assert.Single(await host.Bindings.ListAllByActivationAsync("ticks-2"));
        Assert.False(original.IsActive);
        Assert.Equal(TriggerCardinality.ReservationOnly, replacement.Cardinality);
        var stimulus = original.Metadata[RuntimeKernelScheduleControl.ScheduleStimulusMetadata];
        Assert.Equal(64, stimulus.Length);
        Assert.Equal(stimulus, replacement.Metadata[RuntimeKernelScheduleControl.ScheduleStimulusMetadata]);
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
        host.Schedules.Calls.Clear();

        var orders = await host.ActivateAsync(Orders("orders@2", "second"), "orders-2");
        var ticks = await host.ActivateAsync(Ticks("ticks@2", "PT5M"), "ticks-2");

        Assert.Equal(WorkflowActivationOutcome.Activated, orders.Outcome);
        Assert.Equal("orders-1", orders.ReplacedActivationId);
        Assert.True(host.Serving.Routes().TryStart("POST", "orders", out var route) && route == ("orders@2", "in"));
        // The registry keeps the version instances may still run.
        Assert.True(host.Serving.Registry.Contains("orders@1"));
        Assert.Equal(WorkflowActivationOutcome.Activated, ticks.Outcome);
        Assert.Equal([$"set schedule:ticks:tick {ticks.Slot.Revision} interval:PT5M"], host.Schedules.Calls);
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
        var registrations = FixtureActivityRegistry(KernelHostCapabilities.All,
            additional: scope.ServiceProvider.GetServices<Elsa.Activities.ActivityRegistration>());
        var registry = new KernelActivityRegistry(registrations.All, [], scope.ServiceProvider);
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
        Assert.True(host.Serving.Routes().TryStart("POST", "orders", out var route) && route == ("orders@1", "in"));
    }

    [Fact]
    public async Task A_route_another_definition_serves_refuses_the_publish()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1"), "orders-1");

        var clash = await host.ActivateAsync(ExecutableOf("copy@1", "copy", HttpWorkflow("orders", "copy")), "copy-1");

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.ServingCheck), (clash.Outcome, clash.FailedStep));
        Assert.StartsWith("Definitions 'copy' and 'orders' both start on POST /orders", clash.Diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain("@1", clash.Diagnostic, StringComparison.Ordinal);
        Assert.Null(await host.ReferenceAsync("copy-1"));
        Assert.True(host.Serving.Routes().TryStart("POST", "orders", out var route) && route == ("orders@1", "in"));
    }

    [Fact]
    public async Task A_timer_away_from_where_a_run_begins_refuses_the_publish()
    {
        using var host = new Host();
        var midway = ExecutableOf("late@1", "late", Sequence("root", WriteLine("first", Literal("text", "x")), Node("tick", Types.Timer, [Literal("Interval", "PT1M", "String")])));

        var result = await host.ActivateAsync(midway, "late-1");

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.ServingCheck), (result.Outcome, result.FailedStep));
        Assert.Contains("use a Delay", result.Diagnostic, StringComparison.Ordinal);
        Assert.Empty(host.Schedules.Calls);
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
    public async Task A_channel_the_shell_does_not_declare_is_refused()
    {
        using var host = new Host(new ActivationChannelOptions { AllowAdHocChannels = false, Channels = [new() { Name = KernelServing.DefaultSlotName }] });

        var preview = await host.ActivateAsync(Orders("orders@1"), "orders-1", slot: "preview");

        Assert.Equal((WorkflowActivationOutcome.ChannelNotAllowed, WorkflowActivationStep.ChannelValidation), (preview.Outcome, preview.FailedStep));
        Assert.Empty(host.Serving.Slots);
        Assert.Equal(WorkflowActivationOutcome.Activated, (await host.ActivateAsync(Orders("orders@1"), "orders-1")).Outcome);
    }

    [Fact]
    public async Task A_deactivation_stops_the_schedule()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1"), "orders-1");
        await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        host.Schedules.Calls.Clear();

        var ticks = await host.DeactivateAsync(Ticks("ticks@1"));
        var orders = await host.DeactivateAsync(Orders("orders@1"));

        Assert.Equal(WorkflowActivationOutcome.Deactivated, ticks.Outcome);
        Assert.Equal([$"stop schedule:ticks:tick {ticks.Slot.Revision}"], host.Schedules.Calls);
        Assert.Equal(WorkflowActivationOutcome.Deactivated, orders.Outcome);
        Assert.False(host.Serving.Routes().TryStart("POST", "orders", out _));
        Assert.Empty(host.Serving.Slots);
        Assert.Null(host.Serving.ServedWorkflow("orders").Workflow);
        Assert.True(host.Serving.Registry.Contains("ticks@1"));
    }

    [Fact]
    public async Task A_serving_failure_reverts_the_switch()
    {
        using var host = new Host();
        var first = await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        host.Schedules.FailSet = "schedule:ticks:tick";
        host.Schedules.Calls.Clear();

        var failed = await host.ActivateAsync(Ticks("ticks@2", "PT5M"), "ticks-2");

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.ProjectionActivation), (failed.Outcome, failed.FailedStep));
        Assert.Contains("unavailable", failed.Diagnostic, StringComparison.Ordinal);
        // The slot names the activation it served before, and so does this host.
        Assert.Equal("ticks-1", failed.Slot.ActiveActivationId);
        Assert.Equal("ticks@1", host.Serving.ServedWorkflow("ticks").Workflow?.Id);
        Assert.Equal(WorkflowActivationProjectionState.Active, await host.RecurringSchedules.FindActivationStateAsync("ticks-1"));
        Assert.NotEqual(WorkflowActivationProjectionState.Active, await host.RecurringSchedules.FindActivationStateAsync("ticks-2"));
        Assert.True(failed.Slot.Revision > first.Slot.Revision);
        // The compensation pointed the schedule back at the version the slot serves, at the reverted slot's revision.
        Assert.Null(failed.CompensationDiagnostic);
        Assert.Equal($"set schedule:ticks:tick {failed.Slot.Revision} interval:PT1M", host.Schedules.Calls[^1]);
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
        var ticks = await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");

        host.Restart();
        Assert.False(host.Serving.Registry.Contains("orders@1"));
        var orders = await host.Coordinator.EnsureServingAsync("orders", KernelServing.DefaultSlotName);
        var all = await host.Coordinator.ServeActiveSlotsAsync();

        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, orders.Outcome);
        Assert.All(all, result => Assert.Equal(WorkflowActivationOutcome.AlreadyActive, result.Outcome));
        Assert.Equal(2, all.Count);
        Assert.True(host.Serving.Registry.Contains("orders@1"));
        Assert.True(host.Serving.Routes().TryStart("POST", "orders", out var route) && route == ("orders@1", "in"));
        Assert.Equal([$"set schedule:ticks:tick {ticks.Slot.Revision} interval:PT1M"], host.Schedules.Calls);
        // Serving again writes nothing more.
        host.Schedules.Calls.Clear();
        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, (await host.Coordinator.EnsureServingAsync("ticks", KernelServing.DefaultSlotName)).Outcome);
        Assert.Empty(host.Schedules.Calls);
    }

    [Fact]
    public async Task Peer_refresh_replaces_the_committed_route_and_preserves_older_artifacts_and_local_routes()
    {
        using var host = new Host();
        var serving = new KernelServing { ProtectsRequestStarts = true }.WithPrototypeHttp();
        var peer = host.NewCoordinator(host.Switch, new RuntimeManagedScheduleActors(), serving);
        var local = MapPrototype(ExecutableOf("local@1", "local", HttpWorkflow("local", "local")));
        await serving.ServeHostWorkflowAsync(local);

        var first = await host.ActivateAsync(Orders("orders@1"), "orders-1");
        Assert.True(first.Succeeded);
        Assert.True(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));
        var initial = serving.MatchHttp("POST", "orders")!.Value.Slot!;
        Assert.Equal(first.Slot.Revision, initial.Revision);
        Assert.NotNull(initial.RequestPublication);
        Assert.False(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));

        var replacement = ExecutableOf("orders@2", "orders", HttpWorkflow("ordered", "second"));
        var second = await host.ActivateAsync(replacement, "orders-2");
        Assert.True(second.Succeeded);
        Assert.True(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));
        Assert.Null(serving.MatchHttp("POST", "orders"));
        var updated = serving.MatchHttp("POST", "ordered")!.Value.Slot!;
        Assert.Equal((second.Slot.ActiveActivationId, second.Slot.Revision), (updated.ActivationId, updated.Revision));
        Assert.Equal("orders@2", updated.Workflow.Id);
        Assert.True(serving.Registry.Contains("orders@1"));

        Assert.True((await host.DeactivateAsync(replacement)).Succeeded);
        Assert.True(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));
        Assert.Null(serving.MatchHttp("POST", "ordered"));
        Assert.NotNull(serving.MatchHttp("POST", "local"));
        Assert.True(serving.Registry.Contains("orders@2"));
    }

    [Fact]
    public async Task A_peer_can_publish_a_route_freed_since_its_last_refresh()
    {
        using var host = new Host();
        var serving = new KernelServing().WithPrototypeHttp();
        var peer = host.NewCoordinator(host.Switch, new RuntimeManagedScheduleActors(), serving);
        var original = Orders("orders@1");
        Assert.True((await host.ActivateAsync(original, "orders-1")).Succeeded);
        Assert.True(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));
        Assert.True((await host.DeactivateAsync(original)).Succeeded);
        Assert.NotNull(serving.MatchHttp("POST", "orders"));

        var replacement = ExecutableOf("reused@1", "reused", HttpWorkflow("orders", "new owner"));
        var published = await host.ActivateAsync(replacement, "reused-1", coordinator: peer);
        Assert.True(published.Succeeded);
        Assert.Equal("reused@1", serving.MatchHttp("POST", "orders")!.Value.Slot!.Workflow.Id);
    }

    [Fact]
    public async Task A_peer_refreshes_an_occupied_slot_before_checking_its_replacement()
    {
        using var host = new Host();
        var serving = new KernelServing().WithPrototypeHttp();
        var peer = host.NewCoordinator(host.Switch, new RuntimeManagedScheduleActors(), serving);
        var original = Orders("orders@1");
        var originalShipment = ExecutableOf("ship@1", "ship", HttpWorkflow("ship", "first"));
        Assert.True((await host.ActivateAsync(original, "orders-1")).Succeeded);
        Assert.True((await host.ActivateAsync(originalShipment, "ship-1")).Succeeded);
        Assert.True(await peer.RefreshPeerPublicationsAsync(CancellationToken.None));

        Assert.True((await host.DeactivateAsync(original)).Succeeded);
        var moved = ExecutableOf("ship@2", "ship", HttpWorkflow("orders", "moved"));
        Assert.True((await host.ActivateAsync(moved, "ship-2")).Succeeded);
        Assert.Equal("orders@1", serving.MatchHttp("POST", "orders")!.Value.Slot!.Workflow.Id);

        // Publishing completes the currently occupied slot before it tries to activate the candidate.
        Assert.True((await peer.EnsureServingAsync("ship", KernelServing.DefaultSlotName)).Succeeded);
        Assert.Equal("ship@2", serving.MatchHttp("POST", "orders")!.Value.Slot!.Workflow.Id);

        var later = ExecutableOf("ship@3", "ship", HttpWorkflow("ship", "final"));
        Assert.True((await host.ActivateAsync(later, "ship-3", coordinator: peer)).Succeeded);
        Assert.Equal("ship@3", serving.MatchHttp("POST", "ship")!.Value.Slot!.Workflow.Id);
        Assert.Null(serving.MatchHttp("POST", "orders"));
    }

    [Fact]
    public async Task Startup_adopts_a_published_schedule_before_serving_its_existing_slot()
    {
        using var host = new Host();
        host.Schedules.RequiresPublicationClaims = false;
        var previous = await host.ActivateAsync(Ticks("ticks@1"), "legacy-ticks");
        Assert.True(previous.Succeeded);
        Assert.Empty(await host.Bindings.ListAllByActivationAsync("legacy-ticks"));

        host.Restart();
        var direct = host.NewCoordinator(new AdoptingScheduleSwitch(host.Bindings));
        var refused = Assert.Single(await direct.ServeActiveSlotsAsync());
        Assert.False(refused.Succeeded);
        Assert.Contains("need publication claims", refused.Diagnostic, StringComparison.Ordinal);
        Assert.Empty(host.Schedules.Calls);
        Assert.Empty(await host.Bindings.ListAllByActivationAsync("legacy-ticks"));

        var coordinator = host.NewCoordinator(new AdoptingScheduleSwitch(host.Bindings), new RuntimeManagedScheduleActors());
        var restored = Assert.Single(await coordinator.ServeActiveSlotsAsync());

        Assert.True(restored.Succeeded);
        Assert.Equal(previous.Slot, restored.Slot);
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
        Assert.True(host.Serving.Routes().TryStart("POST", "orders", out _));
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
        Assert.True(host.Serving.Routes().TryStart("POST", "orders", out _));
        Assert.Single(host.Serving.Schedules.All);
    }

    [Fact]
    public async Task A_deactivation_after_a_restart_stops_the_schedule_the_slot_serves()
    {
        using var host = new Host();
        await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        host.Restart();

        var result = await host.DeactivateAsync(Ticks("ticks@1"));

        Assert.Equal(WorkflowActivationOutcome.Deactivated, result.Outcome);
        Assert.Equal([$"stop schedule:ticks:tick {result.Slot.Revision}"], host.Schedules.Calls);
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
            var slotId = WorkflowActivationSlotIdentity.Create(definition, KernelServing.DefaultSlotName);
            var reference = new WorkflowExecutableSourceReference(WorkflowActivationReferenceIdentity.Create(id), identity.ArtifactId, "definition", definition, "1",
                definition, identity.DefinitionVersionId, identity.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published, ActivationId: id, SlotId: slotId);
            var published = await Activator().ActivateAsync(new(new(id, slotId, definition, identity.DefinitionVersionId, identity.ArtifactId,
                reference.SourceReferenceId, 0, PublicationStatus.Candidate, now, null, null, null, KernelServing.DefaultSlotName), executable, reference));
            Assert.True(published.Succeeded, published.Failure?.Message);
        }
        Assert.Equal("first", (await host.Executables.FindAsync("shared@1"))!.Identity.DefinitionId);
        if (restart) host.Restart();
        host.Schedules.Calls.Clear();

        var unpublished = await new UnpublishPublicationSlotRequestHandler(host.Authority, host.Coordinator, records, host.Executables, host.References, host.Clock)
            .UnpublishAsync("second", KernelServing.DefaultSlotName, CancellationToken.None);

        Assert.Null(unpublished.ActiveActivationId);
        Assert.Equal([$"stop schedule:second:tick {unpublished.Revision}"], host.Schedules.Calls);
        Assert.NotNull((await host.ReferenceAsync("publication-second"))!.DeletedAt);
        Assert.Equal("publication-first", (await host.Authority.FindAsync("first", KernelServing.DefaultSlotName))!.ActiveActivationId);
        Assert.Null((await host.ReferenceAsync("publication-first"))!.DeletedAt);

        if (restart) host.Restart();
        var restored = await new RestorePublicationSlotRequestHandler(host.Authority, records, Activator(), host.Executables, host.References, host.Clock)
            .RestoreAsync("second", KernelServing.DefaultSlotName, CancellationToken.None);

        Assert.Equal("shared@1", host.Serving.ServedWorkflow("second").Workflow?.Id);
        Assert.Equal("second", (await host.ReferenceAsync(restored.ActiveActivationId!))!.DefinitionId);
        Assert.Equal("second", Assert.Single(await host.Bindings.ListAllByActivationAsync(restored.ActiveActivationId!)).DefinitionId);
    }

    /// <summary>The default coordinator stamps a scope on the source of a shared executable; a kernel host can restore that publication.</summary>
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
            KernelServing.DefaultSlotName, "second-1", WorkflowActivationSource.Publishing, 0));

        Assert.Equal(WorkflowActivationOutcome.Activated, activated.Outcome);
        Assert.Null((await host.ReferenceAsync("second-1"))!.PublicationScope);
    }

    [Fact]
    public async Task A_deactivation_whose_answer_is_lost_is_finished_as_one_that_committed()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1"), "orders-1");
        await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        host.Schedules.Calls.Clear();
        host.Observer.Refreshes.Clear();
        host.Coordinator = host.NewCoordinator(new LosesDeactivationAnswer(host.Switch));

        var ticks = await host.DeactivateAsync(Ticks("ticks@1"));
        var orders = await host.DeactivateAsync(Orders("orders@1"));

        Assert.Equal(WorkflowActivationOutcome.Deactivated, ticks.Outcome);
        Assert.Null(ticks.Slot.ActiveActivationId);
        Assert.Equal([$"stop schedule:ticks:tick {ticks.Slot.Revision}"], host.Schedules.Calls);
        Assert.Equal(WorkflowActivationOutcome.Deactivated, orders.Outcome);
        Assert.False(host.Serving.Routes().TryStart("POST", "orders", out _));
        Assert.Empty(host.Serving.Slots);
        Assert.Equal(["ticks ticks@1 True 0", "orders orders@1 True 0"], host.Observer.Refreshes);
    }

    [Fact]
    public async Task Ensure_serving_an_empty_slot_drops_what_this_host_still_serves_for_it()
    {
        using var host = new Host();
        var ticks = await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        host.Schedules.Calls.Clear();
        // The slot is emptied past this host, as a deactivation whose finish was lost leaves it.
        var emptied = await host.Switch.TryDeactivateAsync(new("ticks", KernelServing.DefaultSlotName, WorkflowActivationSource.Publishing, ticks.Slot.Revision,
            host.Clock.GetUtcNow()), []);
        Assert.True(emptied.Succeeded);

        var result = await host.Coordinator.EnsureServingAsync("ticks", KernelServing.DefaultSlotName);

        Assert.Equal(WorkflowActivationOutcome.AlreadyInactive, result.Outcome);
        Assert.Empty(host.Serving.Slots);
        Assert.Equal([$"stop schedule:ticks:tick {emptied.Slot.Revision}"], host.Schedules.Calls);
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
        Assert.True(host.Serving.Routes().TryStart("POST", "orders", out var route) && route == ("orders@1", "in"));
        Assert.Equal("orders@1", host.Serving.ServedWorkflow("orders").Workflow?.Id);
    }

    [Fact]
    public async Task The_http_module_rechecks_and_projects_a_route_when_activation_reverts()
    {
        using var services = KernelHttpServedRequestTests.ModuleServices();
        var index = services.GetRequiredKeyedService<Elsa.Activities.ITriggerIndex>(Elsa.Activities.TriggerReach.Request);
        Assert.Same(services.GetRequiredService<Elsa.Activities.ITriggerIndex>(), index);
        var serving = new KernelServing(null, null, [index]);
        using var host = new Host();
        var coordinator = host.NewCoordinator(host.Switch, serving: serving, triggerIndexes: [index]);
        var old = await host.ActivateAsync(Orders("orders@1"), "orders-1", coordinator: coordinator);
        Assert.True(old.Succeeded, old.Diagnostic);
        var original = Assert.Single(KernelActivationCoordinator.DescribeTriggers(serving.Find(old.Slot.SlotId)!.Workflow,
            index.ActivityTypes, slot: serving.Find(old.Slot.SlotId)));
        host.Observer.Fail = true;

        var failed = await host.ActivateAsync(Orders("orders@2"), "orders-2", coordinator: coordinator);

        Assert.Equal(WorkflowActivationStep.TriggerObserverNotification, failed.FailedStep);
        Assert.Equal(old.Slot.ActiveActivationId, failed.Slot.ActiveActivationId);
        Assert.True(failed.Slot.Revision > old.Slot.Revision);
        var restored = serving.Find(old.Slot.SlotId)!;
        Assert.Equal("orders@1", restored.Workflow.Id);
        var trigger = Assert.Single(KernelActivationCoordinator.DescribeTriggers(restored.Workflow, index.ActivityTypes, slot: restored));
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
        host.Schedules.RequiresPublicationClaims = false;
        host.Observer.Fail = true;

        var failed = await host.DeactivateAsync(Ticks("ticks@1"));

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.TriggerObserverNotification), (failed.Outcome, failed.FailedStep));
        Assert.Equal("ticks-1", failed.Slot.ActiveActivationId);
        Assert.Equal("ticks@1", host.Serving.ServedWorkflow("ticks").Workflow?.Id);
        Assert.Equal(claim, Assert.Single(await host.Bindings.ListAllByActivationAsync("ticks-1")));
    }

    [Fact]
    public async Task Failed_managed_deactivation_restores_every_prepared_claim()
    {
        using var host = new Host();
        var executable = Ticks("ticks@1");
        var identity = executable.Identity;
        var activationSwitch = host.Switch;
        host.Coordinator = host.NewCoordinator(activationSwitch, new RuntimeManagedScheduleActors());

        const string activation = "ticks-1";
        const string channel = KernelServing.DefaultSlotName;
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
            Claim(RuntimeKernelScheduleOccurrence.ReservationType, RuntimeKernelScheduleOccurrence.ReservationKey(scheduleKey),
                new() { [RuntimeKernelScheduleControl.ScheduleKeyMetadata] = scheduleKey }),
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
    public async Task A_managed_schedule_refuses_to_serve_an_existing_activation_without_claims()
    {
        using var host = new Host();
        host.Schedules.RequiresPublicationClaims = false;
        Assert.True((await host.ActivateAsync(Ticks("ticks@1"), "ticks-1")).Succeeded);
        Assert.Empty(await host.Bindings.ListAllByActivationAsync("ticks-1"));

        host.Restart();
        var result = Assert.Single(await host.Coordinator.ServeActiveSlotsAsync());

        Assert.False(result.Succeeded);
        Assert.Contains("need publication claims", result.Diagnostic, StringComparison.Ordinal);
        Assert.Empty(host.Schedules.Calls);

        host.Observer.Fail = true;
        var failedDeactivation = await host.DeactivateAsync(Ticks("ticks@1"));
        Assert.Equal("ticks-1", failedDeactivation.Slot.ActiveActivationId);
        Assert.Contains("need publication claims", failedDeactivation.CompensationDiagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Schedules.Calls, call => call.StartsWith("set ", StringComparison.Ordinal));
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
    public async Task A_host_without_schedule_actors_refuses_a_timer_where_it_maps_it()
    {
        using var host = new Host(capabilities: new(Schedules: false));
        host.Coordinator = host.NewCoordinator(host.Switch, new UnavailableScheduleActors(KernelHostCapabilities.SchedulesUnavailable));

        var timer = await host.ActivateAsync(Ticks("ticks@1"), "ticks-1");
        var http = await host.ActivateAsync(Orders("orders@1"), "orders-1");

        // Refused before anything is minted: no reference, and the slot never moved.
        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.Mapping), (timer.Outcome, timer.FailedStep));
        Assert.Equal($"{NativeMappingRefusedException.ActivityUnsupported}: Node 'tick': {KernelHostCapabilities.SchedulesUnavailable}", timer.Diagnostic);
        Assert.Null(timer.Slot.ActiveActivationId);
        Assert.Null(await host.ReferenceAsync("ticks-1"));
        Assert.Null(host.Serving.ServedWorkflow("ticks").Workflow);
        Assert.Equal(WorkflowActivationOutcome.Activated, http.Outcome);
        // Unpublishing what serves stops no schedule, which the stand-in takes without failing.
        Assert.True((await host.DeactivateAsync(Orders("orders@1"))).Succeeded);
    }

    [Fact]
    public async Task The_stand_in_takes_a_stop_and_refuses_a_set()
    {
        var schedules = new UnavailableScheduleActors("no schedules here");

        await schedules.StopAsync("schedule:ticks:tick", 3);

        Assert.Equal("no schedules here", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            schedules.SetAsync("schedule:ticks:tick", 3, new RecurringSchedule("interval", "PT1M"), "schedule-start:ticks:tick").AsTask())).Message);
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
        var queued = await NativeTurn.StartAsync(new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(originalWorkflow)), originalWorkflow);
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
        var queued = await NativeTurn.StartAsync(new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(before)), before);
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
                (await host.Executables.FindAsync(id, token))!, KernelHostCapabilities.All, definition: null, activityRegistry: registry),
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
    public void The_kernel_trigger_extractor_reports_no_triggers()
    {
        IWorkflowTriggerBindingExtractor extractor = new KernelTriggerBindingExtractor();
        var executable = Orders("orders@1");

        Assert.Empty(extractor.Extract(executable));
        Assert.Empty(extractor.Evaluate(executable).NodeOutcomes);
    }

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
        Assert.Equal($"{NativeMappingRefusedException.ActivityUnsupported}: Node 'Wait a moment' (pause): {FixtureDelayUnavailable}",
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
        Assert.Equal($"{NativeMappingRefusedException.ActivityUnsupported}: Node 'call': {FixtureDispatchUnavailable}", refused.Diagnostic);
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

        host.Restart(new KernelHostCapabilities(Timers: false));
        var served = Assert.Single(await host.Coordinator.ServeActiveSlotsAsync());

        Assert.False(served.Succeeded);
        Assert.Equal(WorkflowActivationStep.ActivityRegistration, served.FailedStep);
        Assert.Contains(FixtureDelayUnavailable, served.Diagnostic, StringComparison.Ordinal);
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

    private static readonly KernelHostCapabilities StartRoutesOnly = new(RequestWaits: false);

    [Fact]
    public async Task A_host_whose_edge_serves_no_wait_routes_refuses_a_waiting_http_endpoint_where_it_maps_it()
    {
        using var host = new Host(capabilities: StartRoutesOnly);

        var refused = await host.ActivateAsync(Decisions("decisions@1"), "decisions-1");

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.Mapping), (refused.Outcome, refused.FailedStep));
        Assert.Equal($"{NativeMappingRefusedException.ActivityUnsupported}: Node 'Wait for the decision' (wait): {PrototypeHttpMapping.WaitUnavailable}",
            refused.Diagnostic);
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

        Assert.Equal((WorkflowActivationOutcome.Failed, WorkflowActivationStep.Mapping), (refused.Outcome, refused.FailedStep));
        Assert.Equal($"{NativeMappingRefusedException.ActivityUnsupported}: Node 'in': {PrototypeHttpMapping.WaitUnavailable}", refused.Diagnostic);
    }

    [Fact]
    public async Task A_published_wait_needs_a_literal_template_and_cannot_claim_a_start_shape()
    {
        using var host = new Host();
        Assert.True((await host.ActivateAsync(Approvals("approvals@1"), "approvals-1")).Succeeded);
        var computed = ExecutableOf("computed@1", "computed", Sequence("root", Node("wait", Types.HttpEndpoint,
            [Expression("Path", "JavaScript", "'computed'", "String"), Literal("CanStartWorkflow", false)])));

        var unmappable = await host.ActivateAsync(computed, "computed-1");

        Assert.Equal(WorkflowActivationStep.Mapping, unmappable.FailedStep);
        Assert.Contains("Set a literal Path", unmappable.Diagnostic, StringComparison.Ordinal);

        var conflicting = ExecutableOf("conflicting@1", "conflicting", Sequence("root", Node("wait", Types.HttpEndpoint,
            [Literal("Path", "approvals/{key}"), Literal("SupportedMethods", new[] { "POST" }),
                Literal("RouteValues", new Dictionary<string, string> { ["key"] = "A-7" })])));

        var refused = await host.ActivateAsync(conflicting, "conflicting-1");

        Assert.False(refused.Succeeded);
        Assert.Contains("are a start and a wait", refused.Diagnostic, StringComparison.Ordinal);
        Assert.Equal("approvals@1", KernelHttpEdge.Route(host.Serving, "POST", "/approvals/A-7")?.Route?.Workflow);
    }

    [Fact]
    public async Task The_edge_starts_the_workflow_a_start_route_serves_with_the_request_as_its_trigger()
    {
        using var host = new Host(capabilities: StartRoutesOnly);
        var activated = await host.ActivateAsync(Approvals("approvals@1"), "approvals-1");
        Assert.True(activated.Succeeded, activated.Diagnostic);
        var request = new Native.HttpRequest("POST", "/workflows/http/approvals/A-7", new System.Text.Json.Nodes.JsonObject { ["by"] = "Ada" });

        var start = KernelHttpEdge.Match(host.Serving, request, "/approvals/A-7");

        Assert.NotNull(start);
        Assert.Equal(("approvals@1", false), (start.Workflow, start.RespondBeforeCommit));
        Assert.Equal(Kernel.WorkflowActor.WorkflowActor.ActorType, start.Spec.Type);
        var native = System.Text.Json.Nodes.JsonNode.Parse(start.Spec.Input!)!;
        Assert.Equal("in", native["TriggerNode"]?.GetValue<string>());
        Assert.Equal("A-7", native["Trigger"]?["RouteValues"]?["id"]?.GetValue<string>());
        Assert.Equal("Ada", native["Trigger"]?["Body"]?["by"]?.GetValue<string>());
    }

    [Fact]
    public async Task A_matched_start_selects_the_served_executable_even_when_the_historical_registry_has_a_same_id_replacement()
    {
        using var host = new Host(capabilities: StartRoutesOnly);
        var published = Orders("orders@1");
        Assert.True((await host.ActivateAsync(published, "orders-1")).Succeeded);
        var original = host.Serving.Registry.Get("orders@1");
        var match = Assert.IsType<Native.NativeHttpRouteMatch>(KernelHttpEdge.Route(host.Serving, "POST", "/orders"));
        var different = Orders("orders@1", "replacement");
        var replacement = MapPrototype(new WorkflowExecutable(
            published.Identity with { ArtifactHash = "sha256:replacement" }, different.RootActivity,
            different.CreatedAt, different.CompatibilityMetadata, different.IncidentStrategy));
        Assert.Equal(original.Id, replacement.Id);
        Assert.NotNull(original.ExecutableSelection);
        Assert.NotEqual(original.ExecutableSelection, replacement.ExecutableSelection);
        host.Serving.Registry.Add(replacement);
        Assert.Same(replacement, host.Serving.Registry.Get("orders@1"));

        var start = Assert.IsType<KernelHttpStart>(
            KernelHttpEdge.Start(host.Serving, match, new Native.HttpRequest("POST", "/workflows/http/orders")));

        using var header = System.Text.Json.JsonDocument.Parse(start.Spec.TypeData);
        Assert.Equal(original.ExecutableSelection, header.RootElement.GetProperty("ExecutableSelection").GetString());
    }

    [Fact]
    public async Task The_edge_resolves_a_served_wait_and_refuses_another_method_or_unknown_path()
    {
        using var host = new Host();
        await host.ActivateAsync(Decisions("decisions@1"), "decisions-1");

        var match = Assert.IsType<Native.NativeHttpRouteMatch>(KernelHttpEdge.Route(host.Serving, "POST", "/decisions"));
        var request = new Native.HttpRequest("POST", "/workflows/http/decisions");
        Assert.Equal("http:POST:decisions", KernelHttpEdge.Wait(host.Serving, match, request)?.Key);
        Assert.NotNull(KernelHttpEdge.Route(host.Serving, "POST", "/approvals/A-7"));
        Assert.Null(KernelHttpEdge.Match(host.Serving, new Native.HttpRequest("POST", "/x"), "/decisions"));
        Assert.Null(KernelHttpEdge.Match(host.Serving, new Native.HttpRequest("GET", "/x"), "/approvals/A-7"));
        Assert.Null(KernelHttpEdge.Match(host.Serving, new Native.HttpRequest("POST", "/x"), "/unknown"));
        Assert.Equal(404, KernelHttpEdge.NotFound.StatusCode);

        Assert.True((await host.DeactivateAsync(Decisions("decisions@1"))).Succeeded);
        Assert.Null(KernelHttpEdge.Wait(host.Serving, match, request));
        Assert.Null(KernelHttpEdge.Route(host.Serving, "POST", "/decisions"));
    }

    [Fact]
    public async Task A_matched_route_whose_workflow_stops_serving_before_the_start_starts_nothing()
    {
        using var host = new Host(capabilities: StartRoutesOnly);
        await host.ActivateAsync(Approvals("approvals@1"), "approvals-1");
        var route = KernelHttpEdge.Route(host.Serving, "POST", "/approvals/A-7");
        Assert.NotNull(route);

        Assert.True((await host.DeactivateAsync(Approvals("approvals@1"))).Succeeded);

        Assert.Null(KernelHttpEdge.Start(host.Serving, route, new Native.HttpRequest("POST", "/workflows/http/approvals/A-7")));
    }

    [Fact]
    public async Task A_host_workflow_that_waits_at_an_http_endpoint_is_refused_on_an_edge_without_wait_routes()
    {
        using var host = new Host(capabilities: StartRoutesOnly);
        var waits = Native.Wf.Workflow("waits", Native.TestWf.Sequence("main", Native.PrototypeHttp.HttpEndpoint("start", "waits"),
            Native.PrototypeHttp.HttpEndpoint("decision", "waits/decision"), Native.PrototypeHttp.Respond("out", "ok")));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.Serving.ServeHostWorkflowAsync(waits).AsTask());

        Assert.Contains(PrototypeHttpMapping.WaitUnavailable, refused.Message, StringComparison.Ordinal);
        Assert.Contains("node 'decision'", refused.Message, StringComparison.Ordinal);
        Assert.False(host.Serving.Routes().TryStart("POST", "waits", out _));
    }

    [Fact]
    public void The_edge_answers_each_reply_as_the_test_edges_do()
    {
        var designed = Native.Values.From(new Native.HttpResponse(201, "text/plain", System.Text.Json.Nodes.JsonValue.Create("made"))
            { Headers = new Dictionary<string, string> { ["x-order"] = "7" } });
        var json = Native.Values.From(new Native.HttpResponse(200, "application/json", new System.Text.Json.Nodes.JsonObject { ["ok"] = true }));

        var made = KernelHttpEdge.Answer(new("response", designed));
        Assert.Equal((201, "made", "7"), (made.StatusCode, made.Body, made.Headers["x-order"]));
        Assert.Equal((200, "{\"ok\":true}"), (KernelHttpEdge.Answer(new("response", json)).StatusCode, KernelHttpEdge.Answer(new("response", json)).Body));
        Assert.Equal(204, KernelHttpEdge.Answer(new(null, null, Kernel.Foundation.Contracts.ActorStatus.Finished)).StatusCode);
        Assert.Equal(504, KernelHttpEdge.Answer(new(null, null, Kernel.Foundation.Contracts.ActorStatus.Running, "timeout")).StatusCode);
        Assert.Equal(503, KernelHttpEdge.Answer(new(null, null, null, "lost")).StatusCode);
        Assert.Equal(404, KernelHttpEdge.Answer(new(null, null, null, "missing")).StatusCode);
        Assert.Equal(500, KernelHttpEdge.Answer(new(null, null, Kernel.Foundation.Contracts.ActorStatus.Faulted)).StatusCode);
        // Terminated before it answered is no success.
        var terminated = KernelHttpEdge.Answer(new(null, null, Kernel.Foundation.Contracts.ActorStatus.Cancelled));
        Assert.Equal((503, "The workflow was terminated before it answered."), (terminated.StatusCode, terminated.Body));
    }

    [Fact]
    public void The_edge_uses_only_the_admitted_actor_for_its_run_header()
    {
        var response = Native.Values.From(new Native.HttpResponse(201, "text/plain", System.Text.Json.Nodes.JsonValue.Create("made"))
            { Headers = new Dictionary<string, string> { ["X-Elsa-Workflow-Instance-Id"] = "authored" } });
        var reply = new Kernel.Foundation.Contracts.Reply("response", response);
        Assert.False(KernelHttpEdge.Answer(reply).Headers.ContainsKey(KernelHttpEdge.WorkflowInstanceIdHeader));

        var answer = KernelHttpEdge.Answer(reply with { Actor = new Kernel.Foundation.Contracts.ActorRef("admitted-run") });
        Assert.Equal("admitted-run", Assert.Single(answer.Headers).Value);
    }

    [Theory]
    [InlineData(Kernel.Foundation.Contracts.RefusalReason.RateLimited, 429)]
    [InlineData(Kernel.Foundation.Contracts.RefusalReason.NodeBusy, 503)]
    [InlineData(Kernel.Foundation.Contracts.RefusalReason.InboxFull, 503)]
    public void The_edge_returns_pressure_with_a_retry_delay(Kernel.Foundation.Contracts.RefusalReason reason, int status)
    {
        var reply = new Kernel.Foundation.Contracts.Reply(null, null, Error: reason.ToString())
        {
            RefusalReason = reason,
            RetryAfter = TimeSpan.FromMilliseconds(1_250)
        };

        var answer = KernelHttpEdge.Answer(reply);

        Assert.Equal(status, answer.StatusCode);
        Assert.Equal("2", answer.Headers["Retry-After"]);
        Assert.False(answer.Headers.ContainsKey(KernelHttpEdge.WorkflowInstanceIdHeader));
    }

    [Fact]
    public async Task A_host_workflow_serves_beside_the_publications_and_its_route_conflicts_are_refused()
    {
        using var host = new Host();
        await host.ActivateAsync(Orders("orders@1"), "orders-1");
        var probe = Native.Wf.Workflow("probe", Native.TestWf.Sequence("main", Native.PrototypeHttp.HttpEndpoint("start", "probe"), Native.PrototypeHttp.Respond("out", "ok")));
        var clash = Native.Wf.Workflow("clash", Native.TestWf.Sequence("main", Native.PrototypeHttp.HttpEndpoint("start", "orders"), Native.PrototypeHttp.Respond("out", "no")));

        await host.Serving.ServeHostWorkflowAsync(probe);

        Assert.True(host.Serving.Routes().TryStart("POST", "probe", out var route) && route == ("probe", "start"));
        Assert.True(host.Serving.Routes().TryStart("POST", "orders", out var orders) && orders == ("orders@1", "in"));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => host.Serving.ServeHostWorkflowAsync(clash).AsTask());
    }
}
