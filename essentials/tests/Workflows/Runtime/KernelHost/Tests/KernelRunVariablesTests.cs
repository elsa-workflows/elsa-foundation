using System.Text.Json;
using Elsa.ActorFoundation.Hosting;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Api.Contracts;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Runtime.KernelApi;
using Elsa.Workflows.Runtime.Services.Executables;
using Kernel.Foundation.Contracts;
using Kernel.Native;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// Spec 1266 (#6875): a kernel run's instance details carry each workflow variable's current value, read from the run's
/// committed Native state, while it is suspended and after it ended; redacted without the sensitive-inspect permission
/// and, for a sensitive declaration, for every reader.
/// </summary>
public sealed class KernelRunVariablesTests
{
    private const string Tenant = "default";
    private static readonly BoundScope Scope = EmbeddedTenant.Bind(Tenant);
    // The sensitive value, made at run time so no secret-shaped literal is committed.
    private static readonly string Canary = $"canary-{Guid.NewGuid():N}";
    private static readonly ValueProtectionPolicy Sensitive = new(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true);

    // Total is set before the wait and again after it; Note is never set; a variable named "input" is kept under
    // another Native name; Token is sensitive.
    private static WorkflowExecutable Orders() => Executable(Sequence("root",
            Set("before", "v-total", Literal("value", 15, "Int32")),
            Set("token", "v-token", Literal("value", Canary, "String")),
            Node("wait", Types.Event, [Literal("EventName", "acme.paid", "String")]),
            Set("after", "v-total", Literal("value", 20, "Int32"))),
        Variable("v-total", "Total", 0, "Int32"),
        Variable("v-note", "Note"),
        Variable("v-input", "input", "mine", "String"),
        new RuntimeVariableDeclaration("v-token", "Token", new ValueTypeDescriptor("String"), Sensitive));

    [Theory]
    [InlineData(Modes.Durable, "activity-level")]
    [InlineData(Modes.Balanced, "boundary-level")]
    public async Task A_waiting_runs_details_report_the_committed_execution_mode(string mode, string granularity)
    {
        var executable = Orders();
        var workflow = MapPrototype(executable);
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions());
        var waiting = await NativeTurn.StartAsync(model, workflow, mode: mode);
        for (var turn = 0; turn < 4 && waiting.Native.Waits.Count == 0; turn++)
            waiting = await waiting.ResumeAsync(model);
        Assert.Single(waiting.Native.Waits);

        var reads = new Reads((Run("waiting", ActorStatus.Running, executable.Identity.ArtifactId, suspended: true),
            JsonSerializer.Serialize(waiting.Native)));
        using var shell = await ShellAsync(reads, executable, values: true);

        var view = await DetailsAsync(shell, "waiting");

        Assert.Equal("Suspended", view.Instance.Status);
        Assert.Equal((mode, granularity), (view.PersistenceMode, view.InspectionGranularity));
        Assert.Contains("Total=15", Describe(view));
        Assert.Equal((Scope, new ActorRef("waiting")), Assert.Single(reads.StateReads));
    }

    [Fact]
    public async Task A_suspended_run_and_an_ended_run_show_each_workflow_variables_current_value()
    {
        var executable = Orders();
        var workflow = MapPrototype(executable);
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions());
        var waiting = await NativeTurn.StartAsync(model, workflow);
        Assert.Equal(ActorStatus.Running, waiting.Status);
        var ended = await waiting.DeliverAsync(model, new Message("paid", NativeKinds.Resume,
            JsonSerializer.Serialize(new ResumeStimulus("acme.paid", null))));
        Assert.Equal(ActorStatus.Finished, ended.Status);

        var reads = new Reads(
            (Run("suspended", ActorStatus.Running, executable.Identity.ArtifactId, suspended: true), JsonSerializer.Serialize(waiting.Native)),
            (Run("ended", ActorStatus.Finished, executable.Identity.ArtifactId, endedAt: 2_000), JsonSerializer.Serialize(ended.Native)),
            (Run("faulted", ActorStatus.Faulted, executable.Identity.ArtifactId, endedAt: 2_000), JsonSerializer.Serialize(waiting.Native)));
        using var shell = await ShellAsync(reads, executable, values: true);

        var suspended = await DetailsAsync(shell, "suspended");
        Assert.Equal("Suspended", suspended.Instance.Status);
        Assert.Equal(["input=\"mine\"", "Note=null", "Token=redacted:The variable is sensitive.", "Total=15"], Describe(suspended));

        var finished = await DetailsAsync(shell, "ended");
        Assert.Equal("Completed", finished.Instance.Status);
        Assert.Equal(["input=\"mine\"", "Note=null", "Token=redacted:The variable is sensitive.", "Total=20"], Describe(finished));

        var faulted = await DetailsAsync(shell, "faulted");
        Assert.Equal("Faulted", faulted.Instance.Status);
        Assert.Equal(["input=\"mine\"", "Note=null", "Token=redacted:The variable is sensitive.", "Total=15"], Describe(faulted));
        Assert.Equal([(Scope, new ActorRef("suspended")), (Scope, new ActorRef("ended")), (Scope, new ActorRef("faulted"))], reads.StateReads);
    }

    [Fact]
    public async Task A_reader_without_the_sensitive_inspect_permission_sees_each_variable_redacted()
    {
        var executable = Orders();
        var waiting = await NativeTurn.StartAsync(MapPrototype(executable));
        var reads = new Reads((Run("suspended", ActorStatus.Running, executable.Identity.ArtifactId, suspended: true), JsonSerializer.Serialize(waiting.Native)));
        using var shell = await ShellAsync(reads, executable, values: false);

        var view = await DetailsAsync(shell, "suspended");

        Assert.All(view.Variables!, variable => Assert.True(variable.IsRedacted && variable.Value is null && variable.Presence is null));
        Assert.Equal(["input", "Note", "Token", "Total"], view.Variables!.Select(variable => variable.Name));
        Assert.DoesNotContain(Canary, JsonSerializer.Serialize(view), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_variable_the_committed_state_does_not_hold_is_absent_apart_from_null()
    {
        var executable = Orders();
        var reads = new Reads((Run("old", ActorStatus.Running, executable.Identity.ArtifactId, suspended: true),
            """{"Variables":{"Total":3,"Note":null}}"""));
        using var shell = await ShellAsync(reads, executable, values: true);

        var view = await DetailsAsync(shell, "old");

        Assert.Equal(["input=absent", "Note=null", "Token=redacted:The variable is sensitive.", "Total=3"], Describe(view));
        Assert.Equal(("Balanced", "boundary-level"), (view.PersistenceMode, view.InspectionGranularity));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("""{"Mode":null}""")]
    [InlineData("""{"Mode":"unknown"}""")]
    public async Task A_run_whose_state_cannot_be_read_carries_no_variables_or_inspection_mode(string? state)
    {
        var executable = Orders();
        var reads = new Reads((Run("gone", ActorStatus.Finished, executable.Identity.ArtifactId, endedAt: 2_000), state));
        using var shell = await ShellAsync(reads, executable, values: true);

        var view = await DetailsAsync(shell, "gone");

        Assert.Null(view.Variables);
        AssertNoModeFacts(view);
    }

    [Fact]
    public async Task A_run_can_report_its_committed_mode_without_its_executable_material()
    {
        var executable = Orders();
        var waiting = await NativeTurn.StartAsync(MapPrototype(executable));
        waiting.Native.Mode = Modes.Durable;
        var reads = new Reads((Run("orphan", ActorStatus.Running, "gone@1", suspended: true), JsonSerializer.Serialize(waiting.Native)));
        using var shell = await ShellAsync(reads, executable, values: true);

        var view = await DetailsAsync(shell, "orphan");

        Assert.Null(view.Variables);
        Assert.Equal(("Durable", "activity-level"), (view.PersistenceMode, view.InspectionGranularity));
        Assert.Equal((Scope, new ActorRef("orphan")), Assert.Single(reads.StateReads));
    }

    [Fact]
    public async Task A_timeout_reading_a_durable_checkpoint_leaves_its_inspection_mode_unreported()
    {
        var executable = Orders();
        var reads = new Reads((Run("busy", ActorStatus.Running, executable.Identity.ArtifactId, suspended: true),
            """{"Mode":"Durable"}""")) { Failure = new TimeoutException() };
        using var shell = await ShellAsync(reads, executable, values: true);

        var view = await DetailsAsync(shell, "busy");

        Assert.Equal("Suspended", view.Instance.Status);
        Assert.Null(view.Variables);
        AssertNoModeFacts(view);
    }

    [Fact]
    public async Task The_ephemeral_start_stamp_supplies_the_mode_even_without_a_readable_checkpoint()
    {
        var executable = Orders();
        var reads = new Reads((Run("ephemeral", ActorStatus.Finished, executable.Identity.ArtifactId, endedAt: 2_000, ephemeral: true), null));
        using var shell = await ShellAsync(reads, executable, values: true);

        var view = await DetailsAsync(shell, "ephemeral");

        Assert.Equal(("Ephemeral", "boundary-level"), (view.PersistenceMode, view.InspectionGranularity));
    }

    private static void AssertNoModeFacts(WorkflowInstanceDetailsView view)
    {
        Assert.Null(view.PersistenceMode);
        Assert.Null(view.InspectionGranularity);
        var json = JsonSerializer.SerializeToElement(view);
        Assert.False(json.TryGetProperty(nameof(view.PersistenceMode), out _));
        Assert.False(json.TryGetProperty(nameof(view.InspectionGranularity), out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_isolated_Test_Run_reads_its_variables_from_the_isolated_reads_unless_it_tests_a_published_activity(bool activity)
    {
        var executable = Orders();
        var waiting = await NativeTurn.StartAsync(MapPrototype(executable));
        var view = Run("test", ActorStatus.Running, executable.Identity.ArtifactId, suspended: true);
        var ordinary = new Reads();
        var isolated = new Reads((view, JsonSerializer.Serialize(waiting.Native)));
        var isolatedScope = EmbeddedTenant.Isolate(Scope, "test-runs");
        var header = new Kernel.WorkflowActor.WorkflowRunHeader(executable.Identity.ArtifactId, DefinitionId, true, null, null)
        {
            Model = NativeExecutionModel.ModelKey,
            Ephemeral = activity,
            TestStart = new("scope", DateTimeOffset.UnixEpoch.AddYears(60), Tenant, "partition", "source",
                activity ? IPublishedActivityTestRunReader.SourceKind : "WorkflowDraft", "source-id", null, "version", "artifact", "digest", null)
        };
        var run = new KernelRunReader.Run(KernelRunStates.From(view, header, executable.Identity, Tenant), header, executable, view,
            new KernelRuns(isolatedScope, _ => ValueTask.FromResult<IActorReads>(isolated)));

        var (_, frame) = await new KernelRunInspection(new KernelRuns(Scope, _ => ValueTask.FromResult<IActorReads>(ordinary)))
            .ReadAsync(run, CancellationToken.None);

        Assert.Empty(ordinary.StateReads);
        if (activity)
        {
            Assert.Null(frame);
            Assert.Empty(isolated.StateReads);
            return;
        }
        Assert.NotNull(frame);
        Assert.Equal(15, frame.Values["v-total"].InlineValue!.Value.GetInt32());
        Assert.Equal([(isolatedScope, new ActorRef("test"))], isolated.StateReads);
    }

    private static string[] Describe(WorkflowInstanceDetailsView view) => view.Variables!.Select(variable =>
        variable.IsRedacted ? $"{variable.Name}=redacted:{variable.RedactionReason}"
        : variable.Presence == WorkflowVariableView.Present ? $"{variable.Name}={variable.Value!.Value.GetRawText()}"
        : $"{variable.Name}={variable.Presence}").ToArray();

    private static async Task<WorkflowInstanceDetailsView> DetailsAsync(ServiceProvider shell, string id)
    {
        using var request = shell.CreateScope();
        return Assert.IsType<WorkflowInstanceDetailsView>(await request.ServiceProvider.GetRequiredService<IWorkflowInstanceDetailsService>()
            .GetAsync(new(id), CancellationToken.None));
    }

    private static async Task<ServiceProvider> ShellAsync(Reads reads, WorkflowExecutable executable, bool values)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IWorkflowExecutableStore, InMemoryWorkflowExecutableStore>();
        services.AddSingleton<IPersistenceAccessContextAccessor>(new Access(PersistenceAccessContext.Scoped(new PersistenceScope(Tenant))));
        services.AddSingleton<IActivityInspectionContextAsync>(new Inspection(values));
        services.AddSingleton(new KernelRuns(Scope, _ => ValueTask.FromResult<IActorReads>(reads)));
        services.AddSingleton(TimeProvider.System);
        services.AddFoundationIdentityAbstractions();
        var feature = new WorkflowsRuntimeKernelRetainedApiFeature();
        feature.ConfigureServices(services);
        feature.PostConfigureServices(services);
        var shell = services.BuildServiceProvider();
        await ((InMemoryWorkflowExecutableStore)shell.GetRequiredService<IWorkflowExecutableStore>()).SaveAsync(executable);
        return shell;
    }

    private static ActorView Run(string id, ActorStatus status, string workflow, bool suspended = false, long? endedAt = null, bool ephemeral = false)
    {
        var typeData = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["Model"] = NativeExecutionModel.ModelKey, ["Workflow"] = workflow, ["Version"] = 14, ["Suspended"] = suspended,
            ["Ephemeral"] = ephemeral, ["History"] = History.Full, ["StartedAt"] = 1_000L
        });
        return new ActorView(new ActorHeader(new ActorRef(id), Kernel.WorkflowActor.WorkflowActor.ActorType, Tenant, status, null, null, endedAt,
            typeData, new Dictionary<string, string> { ["definition"] = DefinitionId }), null, null, 3_000);
    }

    /// <summary>The foundation's reads over fixed runs, each with its committed state.</summary>
    private sealed class Reads(params (ActorView View, string? State)[] runs) : IActorReads, IActorCommittedStateReads
    {
        public List<(BoundScope Scope, ActorRef Actor)> StateReads { get; } = [];

        public Exception? Failure { get; init; }

        public ValueTask<CommittedActorCheckpoint?> ReadCommittedStateAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default)
        {
            StateReads.Add((scope, actor));
            if (Failure is not null) throw Failure;
            return ValueTask.FromResult(runs.Where(run => run.View.Header.Ref == actor)
                .Select(run => (CommittedActorCheckpoint?)new CommittedActorCheckpoint(run.State, run.View.Header.Status, false)).FirstOrDefault());
        }

        public ValueTask<ActorView?> GetAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(runs.Select(run => run.View).FirstOrDefault(view => view.Header.Ref == actor));

        public ValueTask<Page<ActorView>> ListAsync(BoundScope scope, ActorQuery query, PageToken? from = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<Page<JournalEntry>> TailAsync(BoundScope scope, ActorRef actor, PageToken? from = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<Page<DeliveryView>> InboxAsync(BoundScope scope, ActorRef actor, PageToken? from = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class Access(PersistenceAccessContext current) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current { get; } = current;
    }

    private sealed class Inspection(bool values) : IActivityInspectionContextAsync
    {
        public string TenantScope => Tenant;
        public string AuditSubject => "reader";
        public string RequestCorrelationId => "request";
        public ValueTask<string> GetAuthorizationProfileAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult("test");
        public ValueTask<bool> CanInspectStructureAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(true);
        public ValueTask<bool> CanInspectSensitiveValuesAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(values);
        public ValueTask<bool> CanResolveSensitiveValuePayloadsAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
