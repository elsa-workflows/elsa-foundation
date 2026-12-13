using System.Text.Json;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activity = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class RegisteredWorkflowStateTests
{
    private const string Probe = "Tests.WorkflowState";
    private const string Undeclared = "Tests.UndeclaredState";

    [Fact]
    public async Task Constructor_state_commits_with_the_result_and_a_fresh_turn_reads_it()
    {
        using var services = Services();
        var workflow = Map(Sequence("sequence", Leaf("write", "write"), Leaf("read", "read")), services);
        Assert.False(workflow.Nodes["write"].CanRunBeforeRecord);
        var model = Model(workflow, services);
        var turn = await NativeTurn.StartAsync(model, workflow, mode: Native.Modes.Durable);
        for (var index = 0; index < 8 && !turn.Native.Results.ContainsKey("write"); index++)
            turn = await ContinueAsync(model, turn);
        Assert.Equal(42, (int?)turn.Native.Results["write"]);
        Assert.Equal(42, (int?)turn.Native.Variables["output"]?["Count"]);
        Assert.Equal("Ready", turn.Labels[Native.NativeLabels.InstanceName]);
        Assert.Equal("order-42", turn.Labels[Native.NativeLabels.CorrelationId]);

        using var freshServices = Services();
        var freshModel = Model(workflow, freshServices);
        for (var index = 0; index < 8 && turn.Status == Contract.ActorStatus.Running; index++)
            turn = await ContinueAsync(freshModel, turn);
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(42, (int?)turn.Native.Results["read"]);
        Assert.Equal(42, (int?)turn.Output?["Count"]);
        Assert.True(turn.Output!.AsObject().ContainsKey("ExplicitNull"));
        Assert.Null(turn.Output["ExplicitNull"]);
    }

    [Theory]
    [InlineData("fault", "probe.failed")]
    [InlineData("refusal", "workflow.state.refused")]
    [InlineData("invalid-outcome", "hosted.outcome-undeclared")]
    public async Task Fault_and_refused_completions_discard_state(string mode, string code)
    {
        using var services = Services();
        var workflow = Map(Leaf("probe", mode), services);
        var turn = await NativeTurn.StartAsync(Model(workflow, services), workflow);
        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(code, turn.SubStatus);
        Assert.Empty(turn.Labels);
        Assert.False(turn.Native.Variables.ContainsKey("output"));
        Assert.Empty(turn.Native.Results);
    }

    [Fact]
    public async Task Absence_from_the_executable_or_registry_cannot_grant_state()
    {
        using var services = Services();
        var workflow = Map(Leaf("probe", "write", Undeclared, declared: false), services);
        var turn = await NativeTurn.StartAsync(Model(workflow, services), workflow);
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.False((bool?)turn.Native.Results["probe"]);
        Assert.Throws<NativeMappingRefusedException>(() => Map(Leaf("probe", "write", Undeclared), services));

        var older = Map(Leaf("probe", "write", declared: false), services);
        Assert.False(older.Nodes["probe"].Hosted!.AccessesWorkflowState);
    }

    [Fact]
    public async Task No_state_grant_for_ephemeral_or_background_execution()
    {
        using var services = Services();
        var workflow = Map(Leaf("probe", "write"), services);
        var turn = await NativeTurn.StartAsync(Model(workflow, services), workflow, mode: Native.Modes.Ephemeral);
        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("workflow.state.refused", turn.SubStatus);
        Assert.False(turn.Native.Variables.ContainsKey("output"));
        Assert.Empty(turn.Labels);

        var background = Leaf("probe", "write", "Tests.BackgroundState");
        Assert.Throws<NativeMappingRefusedException>(() => Map(background, services));

        var closed = MappingStructureTests.Graph("closed", out _, inner: Leaf("probe", "write"));
        Assert.Throws<NativeMappingRefusedException>(() => Map(closed, services));
    }

    private static Task<NativeTurn> ContinueAsync(Native.NativeExecutionModel model, NativeTurn turn)
    {
        Assert.Contains(turn.Sent, message => message.Message.Kind == Native.NativeKinds.Continue);
        return turn.ResumeAsync(model);
    }

    private static ServiceProvider Services() => new ServiceCollection()
        .AddActivity<StateProbe>().AddActivity<UndeclaredProbe>().AddActivity<BackgroundProbe>().BuildServiceProvider();

    private static Native.Workflow Map(ExecutableNode root, ServiceProvider services)
    {
        using var scope = services.CreateScope();
        var registrations = new Activity.ActivityRegistry([
            .. FixtureActivityRegistry(KernelHostCapabilities.All).All,
            .. scope.ServiceProvider.GetServices<Activity.ActivityRegistration>()]);
        return NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, null, activityRegistry: registrations);
    }

    private static Native.NativeExecutionModel Model(Native.Workflow workflow, ServiceProvider services)
    {
        var runner = new RegisteredLeafInvocation(null);
        return new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => runner.RunInScopeAsync(services.CreateAsyncScope(), call, token, appliesConnections: false)
        });
    }

    private static ExecutableNode Leaf(string id, string mode, string type = Probe, bool declared = true) =>
        Node(id, type, type == Undeclared ? [] : [Literal("Mode", mode, "String")], descriptorType: Activity.ActivityRegistry.CatalogConsumer,
            descriptor: new { accessesWorkflowState = declared });

    [Activity.Activity(Probe, AccessesWorkflowState = true), Activity.Version("1.0.0"), Activity.ActivityOutcome("Done"),
     Activity.EffectFree, Activity.ActivitySideEffectProfile(Activity.SideEffectProfile.ReplaySafe)]
    public sealed class StateProbe(Activity.IActivityWorkflowState state) : Activity.Activity<int>
    {
        [Activity.ActivityInput] public string Mode { get; set; } = "write";

        protected override ValueTask<Activity.ActivityTransition> ExecuteAsync(Activity.ActivityExecutionContext context)
        {
            if (Mode == "read")
            {
                Assert.Equal("order-42", state.CorrelationId);
                Assert.Equal("Ready", state.InstanceName);
                Assert.False(state.TryGetOutput("Absent", out _));
                Assert.True(state.TryGetOutput("ExplicitNull", out var empty));
                Assert.Equal(JsonValueKind.Null, empty.ValueKind);
                Assert.True(state.TryGetOutput("Count", out var count));
                return ValueTask.FromResult(Complete(count.GetInt32()));
            }
            state.SetOutput("Count", JsonSerializer.SerializeToElement(42));
            state.SetOutput("ExplicitNull", JsonSerializer.SerializeToElement<object?>(null));
            state.CorrelationId = "order-42";
            state.InstanceName = "Ready";
            Assert.Equal("Ready", state.InstanceName);
            if (Mode == "refusal") Assert.Throws<InvalidOperationException>(() => state.SetOutput(" ", default));
            return ValueTask.FromResult(Mode switch
            {
                "fault" => Fault("probe.failed", "The probe failed."),
                "invalid-outcome" => Complete(42, "Unlisted"),
                _ => Complete(42)
            });
        }
    }

    [Activity.Activity(Undeclared), Activity.Version("1.0.0"), Activity.ActivityOutcome("Done")]
    public sealed class UndeclaredProbe(Activity.IActivityWorkflowState? state = null) : Activity.Activity<bool>
    {
        protected override ValueTask<Activity.ActivityTransition> ExecuteAsync(Activity.ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(state is not null));
    }

    [Activity.Activity("Tests.BackgroundState", AccessesWorkflowState = true), Activity.Version("1.0.0"), Activity.Background]
    public sealed class BackgroundProbe : Activity.Activity<bool>
    {
        [Activity.ActivityInput] public string Mode { get; set; } = "write";
        protected override ValueTask<Activity.ActivityTransition> ExecuteAsync(Activity.ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(true));
    }
}
