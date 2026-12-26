using Elsa.Workflows.Engine.Serving;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Diagnostics;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Contract = Elsa.Workflows.Engine.Contracts;
using Declared = Elsa.Activities;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// Spec 1255 row G18: a Test Run whose step waits for a workflow it names at run time. Such a target has no pin, so the
/// Test Run starts the version that is published when the step runs, as a published run does.
/// </summary>
public sealed class ComputedDispatchTargetTestRunTests
{
    [Fact]
    public async Task A_Test_Run_starts_the_version_that_is_published_when_the_step_runs()
    {
        var turn = await RunAsync("child-definition", testScopeId: "test-scope", Native.ServedDefinition.By(Child("child@2")));

        Assert.True(turn.Status == Contract.ActorStatus.Running, turn.Output?.ToJsonString());
        var (start, detached) = Assert.Single(turn.Children);
        Assert.Equal("child@2", start.Workflow);
        Assert.Equal("child-definition", start.Definition);
        Assert.False(detached);
    }

    [Fact]
    public async Task A_published_run_starts_the_version_that_is_published_when_the_step_runs()
    {
        var turn = await RunAsync("child-definition", testScopeId: null, Native.ServedDefinition.By(Child("child@2")));

        Assert.True(turn.Status == Contract.ActorStatus.Running, turn.Output?.ToJsonString());
        Assert.Equal("child@2", Assert.Single(turn.Children).Start.Workflow);
    }

    [Fact]
    public async Task A_Test_Run_of_a_target_the_host_refuses_starts_nothing()
    {
        var refusal = new Native.ActivityFault(WorkflowTargetFault.Code, WorkflowTargetFault.Ambiguous("child-definition"));

        var turn = await RunAsync("child-definition", testScopeId: "test-scope", Native.ServedDefinition.Refused(refusal));

        Assert.Equal((Contract.ActorStatus.Faulted, refusal.Code), (turn.Status, turn.SubStatus));
        Assert.Equal(refusal.Message, turn.Output?["Message"]?.GetValue<string>());
        Assert.Empty(turn.Children);
    }

    private static Native.Workflow Child(string artifact) =>
        new(artifact, MapShipped(Executable(Sequence("child-root"))).Root, definition: "child-definition") { ExecutableSelection = "selection-" + artifact };

    private static async Task<NativeTurn> RunAsync(string target, string? testScopeId, Native.ServedDefinition served)
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivity<InstalledActivityTests.RunWait>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = new EngineActivityRegistry(FixtureActivityRegistry(EngineHostCapabilities.All).All
            .Concat(scope.ServiceProvider.GetServices<Declared.ActivityRegistration>()), []);
        // The target comes from the run's input, so publication has nothing to pin.
        var step = Node("start", "Tests.RunWait", [Request("Target", "target"), Request("Reference", "target")],
            descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var workflow = NativeExecutableMapper.Map(Executable(step), EngineHostCapabilities.All, definition: null, activityRegistry: registry);
        var invoker = new RegisteredLeafInvocation();
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token),
            ServedWorkflow = _ => served,
            PrepareChildStart = (_, supplied, _, _) =>
                ValueTask.FromResult<(JsonObject?, string?, Native.ActivityFault?)>((supplied ?? [], null, null))
        });
        return await NativeTurn.StartAsync(model, workflow, new JsonObject { ["target"] = target }, testScopeId: testScopeId);
    }
}
