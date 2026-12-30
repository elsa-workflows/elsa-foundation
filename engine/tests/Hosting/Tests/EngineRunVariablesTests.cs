using Elsa.Actors.Hosting;
using Elsa.Workflows.Engine.Serving;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Api.AspNetCore;
using Elsa.Workflows.Engine.Hosting;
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
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Values;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using static Elsa.Workflows.Engine.Hosting.Tests.EnginePublishedExecuteTests;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// Spec 1266 (#6875): an engine run's instance details carry each workflow variable's current value, read from the run's
/// committed Native state, while it is suspended and after it ended; redacted without the sensitive-inspect permission
/// and, for a sensitive declaration, for every reader.
/// </summary>
public sealed partial class EngineRunVariablesTests
{
    private const string Tenant = "default";
    private static readonly BoundScope Scope = EmbeddedActorTenant.Bind(Tenant);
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
        var workflow = MapShipped(executable);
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
        var workflow = MapShipped(executable);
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
        Assert.Equal(["input=\"mine\"", "Note=null", "Token=redacted:The value is sensitive.", "Total=15"], Describe(suspended));

        var finished = await DetailsAsync(shell, "ended");
        Assert.Equal("Completed", finished.Instance.Status);
        Assert.Equal(["input=\"mine\"", "Note=null", "Token=redacted:The value is sensitive.", "Total=20"], Describe(finished));

        var faulted = await DetailsAsync(shell, "faulted");
        Assert.Equal("Faulted", faulted.Instance.Status);
        Assert.Equal(["input=\"mine\"", "Note=null", "Token=redacted:The value is sensitive.", "Total=15"], Describe(faulted));
        Assert.Equal([(Scope, new ActorRef("suspended")), (Scope, new ActorRef("ended")), (Scope, new ActorRef("faulted"))], reads.StateReads);
    }

    [Fact]
    public async Task A_reader_without_the_sensitive_inspect_permission_sees_each_variable_redacted()
    {
        var executable = Orders();
        var waiting = await NativeTurn.StartAsync(MapShipped(executable));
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

        Assert.Equal(["input=absent", "Note=null", "Token=redacted:The value is sensitive.", "Total=3"], Describe(view));
        Assert.Equal(("Balanced", "boundary-level"), (view.PersistenceMode, view.InspectionGranularity));
    }

    [Fact]
    public async Task A_run_shows_the_inputs_it_was_started_with_beside_a_variable_named_input()
    {
        var executable = WithInputs(Orders(), new("Amount", new("Int32"), true), new("Comment", new("String"), false),
            new("Other", new("String"), false), new("Pin", new("String"), true) { IsSensitive = true });
        var waiting = await NativeTurn.StartAsync(MapShipped(executable),
            input: new() { ["Amount"] = 7, ["Comment"] = null, ["Pin"] = Canary });
        var reads = new Reads((Run("started", ActorStatus.Running, executable.Identity.ArtifactId, suspended: true), JsonSerializer.Serialize(waiting.Native)));

        using var shell = await ShellAsync(reads, executable, values: true);
        var view = await DetailsAsync(shell, "started");
        Assert.Equal(["Amount=7", "Comment=null", "Other=absent", "Pin=redacted:The value is sensitive."], Describe(view.Inputs!));
        Assert.Contains("input=\"mine\"", Describe(view));

        using var restricted = await ShellAsync(reads, executable, values: false);
        Assert.All((await DetailsAsync(restricted, "started")).Inputs!, input => Assert.True(input.IsRedacted && input.Value is null));
    }

    [Fact]
    public async Task A_variable_and_an_input_that_supply_a_sensitive_value_are_redacted_too()
    {
        // Neither Copy nor Password is marked. Copy receives Token, and Password is written to it.
        var executable = WithInputs(Executable(Sequence("root",
                Set("copy", "v-copy", VariableRead("value", "v-token")),
                Set("fill", "v-token", Request("value", "Password")),
                Node("wait", Types.Event, [Literal("EventName", "acme.paid", "String")])),
            Variable("v-copy", "Copy"), Variable("v-total", "Total", 3, "Int32"),
            new RuntimeVariableDeclaration("v-token", "Token", new ValueTypeDescriptor("String"), Sensitive)),
            new("Amount", new("Int32"), true), new("Password", new("String"), true));
        var reads = new Reads((Run("copied", ActorStatus.Running, executable.Identity.ArtifactId, suspended: true),
            $$$"""{"Variables":{"Copy":"{{{Canary}}}","Token":"{{{Canary}}}","Total":3,"input":{"Amount":7,"Password":"{{{Canary}}}"} } }"""));
        using var shell = await ShellAsync(reads, executable, values: true);

        var view = await DetailsAsync(shell, "copied");

        Assert.Equal(["Copy=redacted:The value is sensitive.", "Token=redacted:The value is sensitive.", "Total=3"], Describe(view));
        Assert.Equal(["Amount=7", "Password=redacted:The value is sensitive."], Describe(view.Inputs!));
        Assert.DoesNotContain(Canary, JsonSerializer.Serialize(view), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_whose_activity_is_no_longer_installed_shows_its_mode_but_no_values()
    {
        var executable = Executable(Sequence("root", Node("gone", "Acme.Removed", [])), Variable("v-total", "Total", 3, "Int32"));
        var reads = new Reads((Run("removed", ActorStatus.Finished, executable.Identity.ArtifactId, endedAt: 2_000),
            """{"Mode":"Durable","Variables":{"Total":3}}"""));
        using var shell = await ShellAsync(reads, executable, values: true);

        var view = await DetailsAsync(shell, "removed");

        Assert.Null(view.Variables);
        Assert.Null(view.Inputs);
        Assert.Equal("Durable", view.PersistenceMode);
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
        Assert.Null(view.Inputs);
        AssertNoModeFacts(view);
    }

    [Fact]
    public async Task A_run_can_report_its_committed_mode_without_its_executable_material()
    {
        var executable = Orders();
        var waiting = await NativeTurn.StartAsync(MapShipped(executable));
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
    public async Task Cancelling_checkpoint_inspection_preserves_the_cancellation()
    {
        var executable = Orders();
        using var cancellation = new CancellationTokenSource();
        var reads = new Reads((Run("cancelled-read", ActorStatus.Running, executable.Identity.ArtifactId), null))
        {
            BeforeFailure = cancellation.Cancel,
            Failure = new TimeoutException()
        };
        using var shell = await ShellAsync(reads, executable, values: true);
        using var request = shell.CreateScope();

        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.ServiceProvider
            .GetRequiredService<IWorkflowInstanceDetailsService>().GetAsync(new("cancelled-read"), cancellation.Token));
        Assert.Equal(cancellation.Token, cancelled.CancellationToken);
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

    [Fact]
    public async Task The_instance_endpoint_serializes_established_modes_and_omits_the_unknown_pair()
    {
        var executable = Orders();
        var artifact = executable.Identity.ArtifactId;
        var reads = new Reads(
            (Run("durable", ActorStatus.Running, artifact, suspended: true), """{"Mode":"Durable","Variables":{"Total":3}}"""),
            (Run("balanced", ActorStatus.Running, artifact, suspended: true), """{"Mode":"Balanced"}"""),
            (Run("ephemeral", ActorStatus.Finished, artifact, endedAt: 2_000, ephemeral: true), null),
            (Run("absent", ActorStatus.Finished, artifact, endedAt: 2_000), null),
            (Run("unreadable", ActorStatus.Finished, artifact, endedAt: 2_000), "invalid state"),
            (Run("timed-out", ActorStatus.Running, artifact, suspended: true), """{"Mode":"Durable"}""")) { TimedOutActor = "timed-out" };
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddElsaEndpoints();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddAuthentication("EngineExecuteFixture")
            .AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("EngineExecuteFixture", _ => { });
        builder.Services.AddAuthorization();
        var feature = ConfigureShell(builder.Services, reads, values: false);
        await using var app = builder.Build();
        await ((InMemoryWorkflowExecutableStore)app.Services.GetRequiredService<IWorkflowExecutableStore>()).SaveAsync(executable);
        app.UseAuthentication();
        app.UseAuthorization();
        feature.MapEndpoints(app, app.Environment);
        await app.StartAsync();

        var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
        using var http = new HttpClient { BaseAddress = new(address) };
        http.DefaultRequestHeaders.Add("X-Fixture-Subject", "accepted");
        using (var denied = await http.GetAsync("/runtime/workflows/instances/durable"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        http.DefaultRequestHeaders.Add("X-Fixture-Read", "true");

        JsonSerializerOptions strict = new(JsonSerializerDefaults.Web)
        {
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true
        };
        await CheckAsync("durable", "Durable", "activity-level");
        await CheckAsync("balanced", "Balanced", "boundary-level");
        await CheckAsync("ephemeral", "Ephemeral", "boundary-level");
        var absent = await CheckAsync("absent", null, null);
        await CheckAsync("unreadable", null, null);
        await CheckAsync("timed-out", null, null);
        foreach (var required in new[] { "instance", "activities", "incidents", "outputs" })
        {
            var missing = absent.DeepClone().AsObject();
            Assert.True(missing.Remove(required));
            Assert.Throws<JsonException>(() => missing.Deserialize<WorkflowInstanceDetailsView>(strict));
        }

        async Task<JsonObject> CheckAsync(string id, string? mode, string? granularity)
        {
            using var response = await http.GetAsync($"/runtime/workflows/instances/{id}");
            var raw = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {raw}");
            var json = JsonNode.Parse(raw)!.AsObject();
            var view = Assert.IsType<WorkflowInstanceDetailsView>(json.Deserialize<WorkflowInstanceDetailsView>(strict));
            Assert.Equal(id, view.Instance.WorkflowExecutionId);
            Assert.Equal((mode, granularity), (view.PersistenceMode, view.InspectionGranularity));
            Assert.Equal(mode is not null, json.ContainsKey("persistenceMode"));
            Assert.Equal(granularity is not null, json.ContainsKey("inspectionGranularity"));
            return json;
        }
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
    [InlineData("WorkflowDraft")]
    [InlineData(IPublishedActivityTestRunReader.SourceKind)]
    [InlineData(IPublishedActivityTestRunReader.DraftSourceKind)]
    public async Task An_isolated_Test_Run_reads_its_variables_from_the_isolated_reads_unless_it_tests_an_activity(string sourceKind)
    {
        var activity = sourceKind != "WorkflowDraft";
        var executable = Orders();
        var waiting = await NativeTurn.StartAsync(MapShipped(executable));
        var view = Run("test", ActorStatus.Running, executable.Identity.ArtifactId, suspended: true);
        var ordinary = new Reads();
        var isolated = new Reads((view, JsonSerializer.Serialize(waiting.Native)));
        var isolatedScope = EmbeddedActorTenant.Isolate(Scope, "test-runs");
        var header = new Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowRunHeader(executable.Identity.ArtifactId, DefinitionId, true, null, null)
        {
            Model = NativeExecutionModel.ModelKey,
            Ephemeral = activity,
            TestStart = new("scope", DateTimeOffset.UnixEpoch.AddYears(60), Tenant, "partition", "source",
                sourceKind, "source-id", null, "version", "artifact", "digest", null)
        };
        var run = new EngineRunReader.Run(EngineRunStates.From(view, header, executable.Identity, Tenant), header, executable, view,
            new EngineRuns(isolatedScope, _ => ValueTask.FromResult<IActorReads>(isolated)));

        var (_, variables, _, _) = await new EngineRunInspection(new EngineRuns(Scope, _ => ValueTask.FromResult<IActorReads>(ordinary)),
                new RuntimeDurableValueStorageDriverRegistry([]), FixtureActivityRegistry(EngineHostCapabilities.All))
            .ReadAsync(run, fetchesStoredValues: true, CancellationToken.None);

        Assert.Empty(ordinary.StateReads);
        if (activity)
        {
            Assert.Null(variables);
            Assert.Empty(isolated.StateReads);
            return;
        }
        Assert.NotNull(variables);
        Assert.Equal(15, variables["v-total"].InlineValue!.Value.GetInt32());
        Assert.Equal([(isolatedScope, new ActorRef("test"))], isolated.StateReads);
    }

    [Theory]
    // Under Fault, the state of a run that goes on or completed shows that no step raised an incident.
    [InlineData(ActorStatus.Running, "Fault", "{}", false)]
    [InlineData(ActorStatus.Finished, "Fault", "{}", false)]
    // One waits for the run's other work to end, or an operator can retry the step that raised it.
    [InlineData(ActorStatus.Running, "Fault", """{"PendingFault":{"Code":"a","Message":"b"}}""", true)]
    [InlineData(ActorStatus.Running, "Fault", """{"InterventionEnabled":true}""", true)]
    [InlineData(ActorStatus.Finished, "Fault", """{"InterventionEnabled":true}""", true)]
    [InlineData(ActorStatus.Faulted, "Fault", "{}", true)]
    [InlineData(ActorStatus.Cancelled, "Fault", "{}", true)]
    [InlineData(ActorStatus.Finished, "ContinueWithIncidents", "{}", true)]
    // Nothing is known of a run whose state cannot be read.
    [InlineData(ActorStatus.Finished, "Fault", null, true)]
    [InlineData(ActorStatus.Finished, "Fault", "not json", true)]
    public async Task Details_read_the_journal_for_incidents_only_when_the_run_can_have_one(ActorStatus status, string strategy, string? state, bool read)
    {
        var executable = WithIncidentStrategy(Orders(), new(strategy, "1"));
        var reads = new Reads((Run("run", status, executable.Identity.ArtifactId, endedAt: status == ActorStatus.Running ? null : 2_000), state));
        using var shell = await ShellAsync(reads, executable, values: true);

        Assert.Empty((await DetailsAsync(shell, "run")).Incidents);

        Assert.Equal(read ? [new ActorRef("run")] : [], reads.Tails);
    }

    private static string[] Describe(WorkflowInstanceDetailsView view) => Describe(view.Variables!);

    private static string[] Describe(IReadOnlyList<WorkflowValueView> values) => values.Select(value =>
        value.IsRedacted ? $"{value.Name}=redacted:{value.RedactionReason}"
        : value.Presence == WorkflowValueView.Present ? $"{value.Name}={value.Value!.Value.GetRawText()}"
        : $"{value.Name}={value.Presence}").ToArray();

    private static async Task<WorkflowInstanceDetailsView> DetailsAsync(ServiceProvider shell, string id)
    {
        using var request = shell.CreateScope();
        return Assert.IsType<WorkflowInstanceDetailsView>(await request.ServiceProvider.GetRequiredService<IWorkflowInstanceDetailsService>()
            .GetAsync(new(id), CancellationToken.None));
    }

    private static async Task<ServiceProvider> ShellAsync(Reads reads, WorkflowExecutable executable, bool values,
        params IRuntimeDurableValueStorageDriver[] drivers)
    {
        var services = new ServiceCollection();
        ConfigureShell(services, reads, values, drivers);
        var shell = services.BuildServiceProvider();
        await ((InMemoryWorkflowExecutableStore)shell.GetRequiredService<IWorkflowExecutableStore>()).SaveAsync(executable);
        return shell;
    }

    private static WorkflowsRuntimeApiFeature ConfigureShell(IServiceCollection services, Reads reads, bool values,
        params IRuntimeDurableValueStorageDriver[] drivers)
    {
        services.AddSingleton<IWorkflowExecutableStore, InMemoryWorkflowExecutableStore>();
        services.AddSingleton<IPersistenceAccessContextAccessor>(new Access(PersistenceAccessContext.Scoped(new PersistenceScope(Tenant))));
        services.AddSingleton<IActivityInspectionContextAsync>(new Inspection(values));
        services.AddSingleton(new EngineRuns(Scope, _ => ValueTask.FromResult<IActorReads>(reads)));
        services.AddSingleton<IRuntimeDurableValueStorageDriverRegistry>(new RuntimeDurableValueStorageDriverRegistry(drivers));
        services.AddSingleton<Elsa.Activities.IActivityRegistry>(FixtureActivityRegistry(EngineHostCapabilities.All));
        services.AddSingleton(TimeProvider.System);
        services.AddFoundationIdentityAbstractions(options =>
            options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal) { "EngineExecuteFixture" });
        var feature = new WorkflowsRuntimeApiFeature();
        feature.ConfigureServices(services);
        feature.PostConfigureServices(services);
        return feature;
    }

    private static ActorView Run(string id, ActorStatus status, string workflow, bool suspended = false, long? endedAt = null, bool ephemeral = false)
    {
        var typeData = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["Model"] = NativeExecutionModel.ModelKey, ["Workflow"] = workflow, ["Version"] = 14, ["Suspended"] = suspended,
            ["Ephemeral"] = ephemeral, ["History"] = History.Full, ["StartedAt"] = 1_000L
        });
        return new ActorView(new ActorHeader(new ActorRef(id), Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.ActorType, Tenant, status, null, null, endedAt,
            typeData, new Dictionary<string, string> { ["definition"] = DefinitionId }), null, null, 3_000);
    }

    /// <summary>The foundation's reads over fixed runs, each with its committed state.</summary>
    private sealed class Reads(params (ActorView View, string? State)[] runs) : IActorReads, IActorCommittedStateReads, IActorTerminalOutputReads, IActorRecordedValues
    {
        public byte[]? RecordedValue { get; init; }

        public ValueTask<IReadOnlyList<ActorRecordedValue>> ListRecordedValuesAsync(BoundScope scope, ActorRef actor, string activityExecution,
            CancellationToken token = default) => ValueTask.FromResult<IReadOnlyList<ActorRecordedValue>>([]);

        public ValueTask<ActorRecordedValuePayload?> ReadRecordedValueAsync(BoundScope scope, ActorRef actor, string activityExecution, long revision,
            int ordinal, string subject, string correlation, CancellationToken token = default) =>
            ValueTask.FromResult(RecordedValue is null ? null : new ActorRecordedValuePayload(ActorRecordedValueStatus.Recorded, RecordedValue));

        public ValueTask<bool> EraseRecordedValueAsync(BoundScope scope, ActorRef actor, string activityExecution, long revision, int ordinal,
            CancellationToken token = default) => throw new NotSupportedException();

        public ValueTask<int> ExpireRecordedValuesAsync(BoundScope scope, CancellationToken token = default) => throw new NotSupportedException();

        public ActorTerminalOutput? TerminalOutput { get; init; }

        public ValueTask<ActorTerminalOutput?> ReadTerminalOutputAsync(BoundScope scope, ActorRef actor, long endedAt, bool includeValues,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(TerminalOutput);

        public List<(BoundScope Scope, ActorRef Actor)> StateReads { get; } = [];

        public Exception? Failure { get; init; }
        public Action? BeforeFailure { get; init; }
        public string? TimedOutActor { get; init; }

        public ValueTask<CommittedActorCheckpoint?> ReadCommittedStateAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default)
        {
            StateReads.Add((scope, actor));
            if (Failure is not null)
            {
                BeforeFailure?.Invoke();
                throw Failure;
            }
            if (actor.Id == TimedOutActor) throw new TimeoutException();
            return ValueTask.FromResult(runs.Where(run => run.View.Header.Ref == actor)
                .Select(run => (CommittedActorCheckpoint?)new CommittedActorCheckpoint(run.View.Header.TypeData, run.State, run.View.Header.Status, false)).FirstOrDefault());
        }

        public ValueTask<ActorView?> GetAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(runs.Select(run => run.View).FirstOrDefault(view => view.Header.Ref == actor));

        public ValueTask<Page<ActorView>> ListAsync(BoundScope scope, ActorQuery query, PageToken? from = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public List<ActorRef> Tails { get; } = [];

        public ValueTask<Page<JournalEntry>> TailAsync(BoundScope scope, ActorRef actor, PageToken? from = null, CancellationToken cancellationToken = default)
        {
            Tails.Add(actor);
            return ValueTask.FromResult(new Page<JournalEntry>([], null, 3_000) { JournalHeadRevision = 1 });
        }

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
            ValueTask.FromResult(values);
    }
}
