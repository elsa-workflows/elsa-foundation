using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Activities = Elsa.Activities;
using Contract = Elsa.Actors.Core;
using Native = Elsa.Workflows.Engine.Model;
using Parallel = Elsa.Activities.Parallel.Activities.Parallel;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class RegisteredWorkIssueTests
{
    [Fact]
    public async Task Work_of_parallel_branches_is_issued_together_and_keeps_its_own_time_limit()
    {
        using var services = RegisteredParallelTests.Host.BuildServices(
            collection => Activities.ActivityServiceCollectionExtensions.AddActivity<InstalledActivityTests.WorkWait>(collection));
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var children = new[] { Leaf("a"), Leaf("b") };
        var root = Node("parallel", "Elsa.Parallel",
            structure: Structure(Parallel.StructureKind, new
            {
                branches = children.Select(child => new { name = child.ExecutableNodeId, activity = child.ExecutableNodeId }),
                threshold = (int?)null
            }),
            slots: children.Select(child => Slot(Parallel.BranchSlotName(child.ExecutableNodeId), child)).ToArray());
        var workflow = NativeExecutableMapper.Map(Executable(root), EngineHostCapabilities.All, null, activityRegistry: registry);
        var callbacks = new List<string>();
        var workInvocations = new List<string>();
        Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, _) =>
            {
                if (call.WaitCallback?.State is not null)
                    return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete));
                callbacks.Add(call.Node);
                return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Suspend, State: JsonValue.Create(0), Triggers:
                    [new Native.RegisteredWorkTrigger("tests.work", JsonValue.Create(call.Node), call.Node == "a" ? null : TimeSpan.FromMilliseconds(50))]));
            },
            RunRegisteredWork = (_, request, _) =>
            {
                workInvocations.Add(request.Node);
                return ValueTask.FromResult<object?>(null);
            }
        });

        var started = await NativeTurn.StartAsync(Open(), workflow);

        Assert.Equal(2, started.Jobs.Count);
        Assert.Equal(["a", "b"], callbacks);
        var waits = started.Native.Waits.Values.ToDictionary(wait => started.Native.Frames[wait.Frame].Node);
        var a = Assert.IsType<Contract.JobSpec>(waits["a"].Job);
        var b = Assert.IsType<Contract.JobSpec>(waits["b"].Job);
        Assert.Equal(TimeSpan.FromMinutes(5), TimeLimit(a));
        Assert.Equal(TimeSpan.FromMilliseconds(50), TimeLimit(b));

        var first = await started.DeliverAtAsync(Open(), started.Now + 25, Result(b.Key));
        Assert.Equal(Contract.ActorStatus.Running, first.Status);
        Assert.Equal(a, Assert.Single(first.Native.Waits.Values).Job);
        Assert.Empty(first.Jobs);
        var replay = await first.DeliverAtAsync(Open(), started.Now + 26, Result(b.Key));
        Assert.Equal(a, Assert.Single(replay.Native.Waits.Values).Job);
        Assert.Empty(replay.Jobs);
        var completed = await replay.DeliverAtAsync(Open(), started.Now + 27, Result(a.Key));
        Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
        Assert.Empty(completed.Native.Waits);
        Assert.Empty(completed.Jobs);
        Assert.Empty(workInvocations);

        static TimeSpan TimeLimit(Contract.JobSpec job) => JsonSerializer.Deserialize<Native.RegisteredWorkRequest>(job.Arguments!)!.TimeLimit;
        static Contract.Message Result(string key) => new($"job-result/{key}", Contract.Kinds.JobFinished,
            JsonSerializer.Serialize(new Contract.JobFinished(key, null, null)));
    }

    private static ExecutableNode Leaf(string node) =>
        Node(node, "Tests.WorkWait", descriptorType: Activities.ActivityRegistry.CatalogConsumer);
}
