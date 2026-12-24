using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Declared = Elsa.Activities;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// #6762, spec 1255 row G18: a Test Run whose step waits for a workflow it names at run time. The step names a
/// definition, which has no pin, so the Test Run must select the version published when the step runs.
/// </summary>
public sealed class ComputedDispatchTargetTestRunTests
{
    [Fact]
    public async Task A_Test_Run_starts_the_version_that_is_published_when_the_step_runs()
    {
        var turn = await RunAsync("child-definition", testScopeId: "test-scope", Native.ServedDefinition.FromWorkflow(Child("child@2")));

        Assert.True(turn.Status == Contract.ActorStatus.Running, turn.Output?.ToJsonString());
        var (start, detached) = Assert.Single(turn.Children);
        Assert.Equal("child@2", start.Workflow);
        Assert.Equal("child-definition", start.Definition);
        Assert.False(detached);
    }

    /// <summary>Control: the same step outside a Test Run starts the served version today.</summary>
    [Fact]
    public async Task A_published_run_starts_the_version_that_is_published_when_the_step_runs()
    {
        var turn = await RunAsync("child-definition", testScopeId: null, Native.ServedDefinition.FromWorkflow(Child("child@2")));

        Assert.True(turn.Status == Contract.ActorStatus.Running, turn.Output?.ToJsonString());
        Assert.Equal("child@2", Assert.Single(turn.Children).Start.Workflow);
    }

    /// <summary>Control: a Test Run does not guess, whatever the fault code is.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Test_Run_of_a_target_without_one_live_version_starts_nothing(bool several)
    {
        var turn = await RunAsync("child-definition", testScopeId: "test-scope",
            several ? Native.ServedDefinition.SeveralServe : Native.ServedDefinition.None);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Empty(turn.Children);
    }

    private static Native.Workflow Child(string artifact) =>
        new(artifact, new Native.Node("child-root", typeof(Native.WriteLine)), definition: "child-definition") { ExecutableSelection = "selection-" + artifact };

    private static async Task<NativeTurn> RunAsync(string target, string? testScopeId, Native.ServedDefinition served)
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivity<InstalledActivityTests.RunWait>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = new KernelActivityRegistry(FixtureActivityRegistry(KernelHostCapabilities.All).All
            .Concat(scope.ServiceProvider.GetServices<Declared.ActivityRegistration>()), []);
        // The target comes from the run's input, so publication has nothing to pin.
        var step = Node("start", "Tests.RunWait", [Request("Target", "target"), Request("Reference", "target")],
            descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var workflow = NativeExecutableMapper.Map(Executable(step), KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var invoker = new RegisteredLeafInvocation(null);
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token),
            ServedWorkflow = _ => served,
            ValidateTestRunChildInputs = (_, supplied, _) =>
                ValueTask.FromResult<(JsonObject?, Native.ActivityFault?)>((supplied ?? [], null))
        });
        return await NativeTurn.StartAsync(model, workflow, new JsonObject { ["target"] = target }, testScopeId: testScopeId);
    }
}
